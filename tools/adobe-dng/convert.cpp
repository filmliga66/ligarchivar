#include "bayer-pattern.h"
#include "dng_camera_profile.h"
#include "dng_exceptions.h"
#include "dng_exif.h"
#include "dng_file_stream.h"
#include "dng_host.h"
#include "dng_ifd.h"
#include "dng_image.h"
#include "dng_image_writer.h"
#include "dng_info.h"
#include "dng_negative.h"
#include "dng_shared.h"

#include <algorithm>
#include <array>
#include <cmath>
#include <fstream>
#include <iostream>
#include <stdexcept>
#include <string>
#include <string_view>
#include <vector>

namespace {

void require(bool valid, const char *message)
{
    if (!valid)
        throw std::runtime_error(message);
}

struct CaptureTime {
    std::string date;
    std::string offset;
    std::string subseconds;

    static void readTag(void *context, int tag, int type, int length, unsigned, void *stream, INT64)
    {
        auto &time = *static_cast<CaptureTime *>(context);
        std::string *field = nullptr;
        switch (tag)
        {
            case 0x9003: field = &time.date; break;
            case 0x9011: field = &time.offset; break;
            case 0x9291: field = &time.subseconds; break;
            default: return;
        }
        require(type == ttAscii && length > 0 && length <= 32, "Ungültige EXIF-Aufnahmezeit.");
        std::array<char, 33> value{};
        auto &input = *static_cast<LibRaw_abstract_datastream *>(stream);
        require(input.read(value.data(), 1, length) == length, "EXIF-Aufnahmezeit ist abgeschnitten.");
        *field = value.data();
        if (field->find_first_not_of(" :") == std::string::npos)
            field->clear();
    }

    dng_date_time_info toExif() const
    {
        dng_date_time_info info;
        if (date.empty())
            return info;
        dng_date_time timestamp;
        require(timestamp.Parse(date.c_str()), "Ungültige EXIF-Aufnahmezeit.");
        info.SetDateTime(timestamp);
        info.SetOffsetTime(dng_string(offset.c_str()));
        info.SetSubseconds(dng_string(subseconds.c_str()));
        return info;
    }
};

struct CameraRaw {
    LibRaw decoder;
    CaptureTime capture;
    dng_rect bounds;
    dng_rect active;
    dng_rect crop;
    std::string make;
    std::string model;
    uint32 channels = 0;
    uint32 orientation = 1;
    std::array<uint8, 4> cfa{};
    std::array<real64, 4> black{};
    uint32 white = 0;
    uint32 bayerPhase = 0;
    bool canReplace = false;

    explicit CameraRaw(const char *path)
    {
        decoder.set_exifparser_handler(CaptureTime::readTag, &capture);
        require(decoder.open_file(path) == LIBRAW_SUCCESS && decoder.imgdata.idata.raw_count == 1
                && decoder.unpack() == LIBRAW_SUCCESS && decoder.error_count() == 0,
                "Kamera-RAW konnte nicht vollständig dekodiert werden oder enthält mehrere Aufnahmen.");
        const auto &data = decoder.imgdata;
        const auto &size = data.sizes;
        require(data.idata.dng_version == 0 && size.raw_width > 0 && size.raw_height > 0
                && size.pixel_aspect == 1.0, "Dieses RAW-Bildlayout wird nicht unterstützt.");
        bounds = dng_rect(size.raw_height, size.raw_width);
        active = dng_rect(size.top_margin, size.left_margin,
                          size.top_margin + size.height, size.left_margin + size.width);
        require(!active.IsEmpty() && (active & bounds) == active, "Ungültige aktive Sensorfläche.");
        make = data.idata.make;
        model = data.idata.model;
        require(size.flip >= 0 && size.flip < 8, "Unbekannte RAW-Bildorientierung.");
        constexpr std::array<uint32, 8> orientations{1, 2, 4, 3, 5, 8, 6, 7};
        orientation = orientations[size.flip];

        const auto &raw = data.rawdata;
        if (raw.raw_image && data.idata.filters >= 1000 && data.idata.colors == 3)
        {
            channels = 1;
            const auto pattern = readBayerPattern(decoder);
            cfa = pattern.colors;
            black = pattern.black;
            bayerPhase = pattern.phase;
        }
        else if (!data.idata.filters && data.idata.colors == 3 && (raw.color3_image || raw.color4_image))
            channels = 3;
        else if (!data.idata.filters && data.idata.colors == 1 && raw.raw_image)
            channels = 1;
        else
            throw std::runtime_error("Dieses RAW-Sensorlayout wird nicht unterstützt.");

        const unsigned storageChannels = raw.raw_image ? 1 : raw.color3_image ? 3 : 4;
        require(size.raw_pitch % (storageChannels * sizeof(uint16)) == 0
                && size.raw_pitch / (storageChannels * sizeof(uint16)) >= size.raw_width,
                "Ungültige Zeilenlänge der RAW-Bilddaten.");
        require(data.color.cblack[4] == 0 && data.color.cblack[5] == 0,
                "Dieses RAW-Schwarzwertmuster wird nicht unterstützt.");
        if (!isBayer())
            for (uint32 channel = 0; channel < channels; ++channel)
                black[channel] = real64(data.color.black) + data.color.cblack[channel];
        white = data.color.maximum;
        require(white > 0 && white <= 65535
                && std::all_of(black.begin(), black.end(), [this](real64 level) { return level < white; }),
                "Ungültiger RAW-Weiß- oder Schwarzwert.");

        crop = active;
        const auto &inset = size.raw_inset_crops[0];
        if (inset.cwidth && inset.cheight)
        {
            const dng_rect area(inset.ctop, inset.cleft, inset.ctop + inset.cheight, inset.cleft + inset.cwidth);
            if ((area & active) == area)
                crop = area;
        }
        // Canon reports inclusive lower/right boundaries in the original CR2 sensor metadata.
        const auto &canonCrop = data.makernotes.canon.DefaultCropAbsolute;
        const dng_rect canonArea(canonCrop.t, canonCrop.l, canonCrop.b + 1, canonCrop.r + 1);
        if (data.idata.normalized_make == std::string_view("Canon") && canonArea.W() > 1
            && canonArea.H() > 1 && (canonArea & active) == canonArea)
            crop = canonArea;

        // Release only the full CR2 mosaic checked against a complete reference capture.
        // In particular LibRaw reconstructs and clips the channels of Canon sRAW on unpack.
        if (data.idata.normalized_make == std::string_view("Canon")
            && data.idata.normalized_model == std::string_view("EOS 350D") && channels == 1
            && bounds == dng_rect(2328, 3516) && active == dng_rect(14, 42, 2328, 3516)
            && crop == dng_rect(19, 52, 2323, 3508) && cfa == std::array<uint8, 4>{0, 1, 1, 2})
        {
            std::ifstream input(path, std::ios::binary);
            std::array<char, 12> header{};
            canReplace = input.read(header.data(), header.size())
                         && std::string_view(header.data() + 8, 4) == std::string_view("CR\x02\0", 4);
        }
    }

    bool isBayer() const { return decoder.imgdata.idata.filters != 0; }

    uint16 sample(unsigned row, unsigned col, unsigned channel) const
    {
        const auto &data = decoder.imgdata;
        const auto &raw = data.rawdata;
        const auto stride = data.sizes.raw_pitch / sizeof(uint16);
        if (raw.raw_image)
            return raw.raw_image[row * stride + col];
        if (raw.color3_image)
            return raw.color3_image[row * (stride / 3) + col][channel];
        return raw.color4_image[row * (stride / 4) + col][channel];
    }
};

dng_pixel_buffer rowBuffer(const CameraRaw &raw, int32 row, uint16 *samples)
{
    return dng_pixel_buffer(dng_rect(row, 0, row + 1, raw.bounds.W()), 0, raw.channels,
                            ttShort, pcInterleaved, samples);
}

void fillImage(const CameraRaw &raw, dng_image &image)
{
    std::vector<uint16> samples(raw.bounds.W() * raw.channels);
    for (int32 row = 0; row < raw.bounds.H(); ++row)
    {
        for (int32 col = 0; col < raw.bounds.W(); ++col)
            for (uint32 channel = 0; channel < raw.channels; ++channel)
                samples[col * raw.channels + channel] = raw.sample(row, col, channel);
        image.Put(rowBuffer(raw, row, samples.data()));
    }
}

dng_matrix_3by3 cameraMatrix(const CameraRaw &raw)
{
    const auto &color = raw.decoder.imgdata.color;
    dng_matrix_3by3 matrix;
    for (int row = 0; row < 3; ++row)
        for (int col = 0; col < 3; ++col)
            matrix[row][col] = color.cam_xyz[row][col];
    require(matrix.MaxEntry() > 0, "Für dieses Farb-RAW ist keine Kameramatrix verfügbar.");
    return matrix;
}

dng_vector cameraNeutral(const CameraRaw &raw)
{
    const auto &color = raw.decoder.imgdata.color;
    if (!std::all_of(color.cam_mul, color.cam_mul + 3, [](float value) { return std::isfinite(value) && value > 0; }))
        return {};
    return dng_vector_3(real64(color.cam_mul[1]) / color.cam_mul[0], 1,
                        real64(color.cam_mul[1]) / color.cam_mul[2]);
}

void setColor(const CameraRaw &raw, dng_negative &negative)
{
    if (!raw.isBayer() && raw.channels == 1)
    {
        negative.SetMonochrome();
        negative.SetBlackLevel(raw.black[0]);
        negative.SetWhiteLevel(raw.white);
        return;
    }
    negative.SetRGB();
    if (raw.isBayer())
    {
        negative.SetBayerMosaic(raw.bayerPhase);
        negative.SetQuadBlacks(raw.black[0], raw.black[1], raw.black[2], raw.black[3]);
        negative.SetWhiteLevel(raw.white);
    }
    else
        for (uint32 channel = 0; channel < raw.channels; ++channel)
        {
            negative.SetBlackLevel(raw.black[channel], channel);
            negative.SetWhiteLevel(raw.white, channel);
        }

    AutoPtr<dng_camera_profile> profile(new dng_camera_profile());
    profile->SetCalibrationIlluminant1(lsD65);
    profile->SetColorMatrix1(cameraMatrix(raw));
    negative.AddProfile(profile);

    const auto neutral = cameraNeutral(raw);
    if (neutral.NotEmpty())
        negative.SetCameraNeutral(neutral);
}

void verifyColor(const CameraRaw &raw, const dng_shared &shared)
{
    const auto &profile = shared.fCameraProfile;
    const auto &actual = profile.fColorMatrix1;
    const auto &neutral = shared.fAsShotNeutral;
    const auto &balance = shared.fAnalogBalance;
    const auto colorChannels = raw.isBayer() ? 3 : raw.channels;
    require(shared.fExtraCameraProfiles.empty()
            && profile.fColorMatrix2.IsEmpty() && profile.fColorMatrix3.IsEmpty()
            && profile.fForwardMatrix1.IsEmpty() && profile.fReductionMatrix1.IsEmpty()
            && shared.fCameraCalibration1.IsEmpty()
            && (balance.IsEmpty() || balance.Count() == colorChannels)
            && !shared.fAsShotWhiteXY.IsValid(),
            "Das DNG enthält nicht übertragene Farbkalibrierungsdaten.");
    // The writer also emits the identity AnalogBalance, which carries no correction.
    for (uint32 channel = 0; channel < balance.Count(); ++channel)
        require(balance[channel] == 1, "Das DNG enthält einen unerwarteten analogen Farbabgleich.");
    if (!raw.isBayer() && raw.channels == 1)
    {
        require(actual.IsEmpty() && neutral.IsEmpty(), "Unerwartete Farbdaten im monochromen DNG.");
        return;
    }

    // Compare the parsed tags before dng_negative can normalize or substitute them.
    // The SDK normalizes the source matrix and stores it in units of 1/10000.
    auto expected = cameraMatrix(raw);
    dng_camera_profile::NormalizeColorMatrix(expected);
    require(actual.Rows() == 3 && actual.Cols() == 3 && profile.fCalibrationIlluminant1 == lsD65,
            "DNG-Kamerafarbmatrix oder Referenzlicht stimmt nicht mit der Quelle überein.");
    for (int row = 0; row < 3; ++row)
        for (int col = 0; col < 3; ++col)
            require(std::abs(actual[row][col] - expected[row][col]) <= 0.00005,
                    "DNG-Kamerafarbmatrix stimmt nicht mit der Quelle überein.");

    auto expectedNeutral = cameraNeutral(raw);
    if (expectedNeutral.NotEmpty())
        expectedNeutral.Scale(1.0 / expectedNeutral.MaxEntry());
    require(neutral.Count() == expectedNeutral.Count(), "DNG-Weißabgleich stimmt nicht mit der Quelle überein.");
    // AsShotNeutral is stored in units of 1/1000000. Allow half a unit plus floating-point error.
    for (uint32 channel = 0; channel < neutral.Count(); ++channel)
        require(std::abs(neutral[channel] - expectedNeutral[channel]) <= 0.000000500001,
                "DNG-Weißabgleich stimmt nicht mit der Quelle überein.");
}

void writeDng(const CameraRaw &raw, const char *target, bool modern)
{
    dng_host host;
    const auto version = modern ? dngVersion_1_7_1_0 : dngVersion_1_4_0_0;
    host.SetSaveDNGVersion(version);
    AutoPtr<dng_negative> negative(host.Make_dng_negative());
    const auto name = raw.model.starts_with(raw.make) ? raw.model : raw.make + " " + raw.model;
    negative->SetModelName(name.c_str());
    negative->SetLocalName(name.c_str());
    negative->SetBaseOrientation(dng_orientation::TIFFtoDNG(raw.orientation));
    negative->SetActiveArea(raw.active);
    negative->SetDefaultCropOrigin(raw.crop.l - raw.active.l, raw.crop.t - raw.active.t);
    negative->SetDefaultCropSize(raw.crop.W(), raw.crop.H());
    auto &exif = *negative->GetExif();
    exif.fMake.Set_ASCII(raw.make.c_str());
    exif.fModel.Set_ASCII(raw.model.c_str());
    exif.fDateTimeOriginal = raw.capture.toExif();
    exif.fSoftware.Set_ASCII("Ligarchivar (Adobe DNG SDK)");
    setColor(raw, *negative);

    AutoPtr<dng_image> image(host.Make_dng_image(raw.bounds, raw.channels, ttShort));
    fillImage(raw, *image);
    negative->SetStage1Image(image);
    dng_image_writer writer;
    if (modern)
        negative->LosslessCompressJXL(host, writer);
    dng_file_stream output(target, true);
    writer.WriteDNG(host, output, *negative, nullptr, version);
    output.Flush();
}

void verifyDng(const CameraRaw &raw, const char *target, bool modern)
{
    dng_host host;
    dng_file_stream stream(target);
    dng_info info;
    info.Parse(host, stream);
    info.PostParse(host);
    require(info.IsValidDNG() && info.fIFD.size() == 1 && info.fChainedIFD.empty()
            && info.fMainIndex == 0 && info.fShared->fOriginalRawFileDataCount == 0
            && info.fShared->fDNGBackwardVersion <= info.fShared->fDNGVersion,
            "Kein eindeutiges DNG-Hauptbild ohne eingebettetes RAW.");
    const auto &ifd = *info.fIFD.front();
    const auto expectedVersion = !modern ? dngVersion_1_4_0_0
        : raw.isBayer() ? dngVersion_1_7_1_0 : dngVersion_1_7_0_0;
    require(info.fShared->fDNGVersion == expectedVersion && ifd.fCompression == (modern ? ccJXL : ccJPEG),
            "DNG-Version oder verlustfreie Kompression entspricht nicht dem Ausgabeprofil.");
    const auto photometric = raw.isBayer() ? piCFA : piLinearRaw;
    require(ifd.Bounds() == raw.bounds && ifd.fActiveArea == raw.active
            && ifd.fSamplesPerPixel == raw.channels && ifd.fPhotometricInterpretation == photometric
            && ifd.fPlanarConfiguration == pcInterleaved && ifd.fLinearizationTableCount == 0
            && ifd.fBlackLevelDeltaHCount == 0 && ifd.fBlackLevelDeltaVCount == 0
            && ifd.fOpcodeList1Count == 0 && ifd.fOpcodeList2Count == 0 && ifd.fOpcodeList3Count == 0
            && ifd.fDefaultCropOriginH == dng_urational(raw.crop.l - raw.active.l, 1)
            && ifd.fDefaultCropOriginV == dng_urational(raw.crop.t - raw.active.t, 1)
            && ifd.fDefaultCropSizeH == dng_urational(raw.crop.W(), 1)
            && ifd.fDefaultCropSizeV == dng_urational(raw.crop.H(), 1),
            "RAW-Bildtyp, aktive Fläche oder Beschnitt stimmen nicht mit der Quelle überein.");
    for (uint32 channel = 0; channel < raw.channels; ++channel)
        require(ifd.fBitsPerSample[channel] == 16 && ifd.fWhiteLevel[channel] == raw.white,
                "DNG-Bittiefe oder Weißwert stimmt nicht mit der Quelle überein.");
    if (raw.isBayer())
    {
        require(ifd.fCFALayout == 1 && ifd.fCFARepeatPatternRows == 2 && ifd.fCFARepeatPatternCols == 2
                && ifd.fCFAPlaneColor[0] == 0 && ifd.fCFAPlaneColor[1] == 1 && ifd.fCFAPlaneColor[2] == 2
                && (ifd.fBlackLevelRepeatRows == 1 || ifd.fBlackLevelRepeatRows == 2)
                && (ifd.fBlackLevelRepeatCols == 1 || ifd.fBlackLevelRepeatCols == 2),
                "DNG-Farbfilteranordnung stimmt nicht mit der Quelle überein.");
        for (int row = 0; row < 2; ++row)
            for (int col = 0; col < 2; ++col)
                require(ifd.fCFAPattern[row][col] == raw.cfa[row * 2 + col]
                        && ifd.fBlackLevel[row % ifd.fBlackLevelRepeatRows][col % ifd.fBlackLevelRepeatCols][0]
                           == raw.black[row * 2 + col],
                        "DNG-Farbfiltermuster oder Schwarzwerte stimmen nicht mit der Quelle überein.");
    }
    else
        for (uint32 channel = 0; channel < raw.channels; ++channel)
            require(ifd.fBlackLevelRepeatRows == 1 && ifd.fBlackLevelRepeatCols == 1
                    && ifd.fBlackLevel[0][0][channel] == raw.black[channel],
                    "DNG-Schwarzwerte stimmen nicht mit der Quelle überein.");

    verifyColor(raw, *info.fShared);
    AutoPtr<dng_negative> negative(host.Make_dng_negative());
    negative->Parse(host, stream, info);
    negative->PostParse(host, stream, info);
    const auto &exif = *negative->GetExif();
    const auto &timestamp = exif.fDateTimeOriginal;
    const auto offset = timestamp.TimeZone().IsValid() ? std::string(timestamp.OffsetTime().Get()) : "";
    require(exif.fMake.Get() == raw.make && exif.fModel.Get() == raw.model
            && negative->BaseOrientation().GetTIFF() == raw.orientation
            && timestamp.DateTime() == raw.capture.toExif().DateTime()
            && timestamp.Subseconds().Get() == raw.capture.subseconds
            && offset == raw.capture.offset,
            "Kamera, Bildorientierung oder Aufnahmezeit stimmen nicht mit der Quelle überein.");
    negative->ReadStage1Image(host, stream, info);
    const auto &image = *negative->Stage1Image();
    require(image.Bounds() == raw.bounds && image.Planes() == raw.channels && image.PixelType() == ttShort,
            "DNG-Bilddaten konnten nicht im erwarteten Format gelesen werden.");
    std::vector<uint16> samples(raw.bounds.W() * raw.channels);
    for (int32 row = 0; row < raw.bounds.H(); ++row)
    {
        auto buffer = rowBuffer(raw, row, samples.data());
        image.Get(buffer);
        for (int32 col = 0; col < raw.bounds.W(); ++col)
            for (uint32 channel = 0; channel < raw.channels; ++channel)
                require(samples[col * raw.channels + channel] == raw.sample(row, col, channel),
                        "Die dekodierten RAW-Bildwerte stimmen nicht überein.");
    }
}

}

int main(int argc, char **argv)
{
    if (argc == 2 && std::string_view(argv[1]) == "--version")
    {
        std::cout << "ligarchivar-dng 1; Adobe DNG SDK " << kDNGSDK_GetInfoVersion
                  << "; LibRaw " << LibRaw::version() << '\n';
        return 0;
    }
    if (argc != 5 || (std::string_view(argv[1]) != "convert" && std::string_view(argv[1]) != "verify")
        || (std::string_view(argv[2]) != "1.4" && std::string_view(argv[2]) != "1.7"))
    {
        std::cerr << "Usage: ligarchivar-dng convert|verify 1.4|1.7 source.raw destination.dng\n";
        return 2;
    }
    try
    {
        const CameraRaw raw(argv[3]);
        const bool modern = std::string_view(argv[2]) == "1.7";
        if (std::string_view(argv[1]) == "convert")
            writeDng(raw, argv[4], modern);
        else
        {
            verifyDng(raw, argv[4], modern);
            std::cout << (raw.canReplace ? "complete" : "samples") << '\n';
        }
        return 0;
    }
    catch (const dng_exception &exception)
    {
        std::cerr << "Adobe DNG SDK: " << exception.ErrorCode() << '\n';
    }
    catch (const std::exception &exception)
    {
        std::cerr << exception.what() << '\n';
    }
    return 1;
}
