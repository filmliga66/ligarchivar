#include "bayer-pattern.h"

#include <cstring>
#include <iostream>

int main()
{
    // LibRaw rounds up odd margins for ordinary Bayer cameras when opening a
    // RAW. Set an odd active origin directly to exercise the coordinate contract.
    LibRaw decoder;
    auto &data = decoder.imgdata;
    data.sizes.top_margin = 1;
    data.sizes.left_margin = 2;
    std::strcpy(data.idata.cdesc, "RGBG");
    data.idata.filters = 0xb4b4b4b4; // channels R, G1 / G2, B at the active origin
    data.color.black = 64;
    data.color.cblack[0] = 1;
    data.color.cblack[1] = 2;
    data.color.cblack[2] = 3;
    data.color.cblack[3] = 4;

    const auto pattern = readBayerPattern(decoder);
    if (pattern.colors != std::array<std::uint8_t, 4>{0, 1, 1, 2}
        || pattern.black != std::array<double, 4>{65, 66, 68, 67} || pattern.phase != 1)
    {
        std::cerr << "The visible Bayer pattern or per-channel black levels were shifted by the sensor margin.\n";
        return 1;
    }
}
