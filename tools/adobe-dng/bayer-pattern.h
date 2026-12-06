#pragma once

#include <libraw/libraw.h>

#include <algorithm>
#include <array>
#include <cstdint>
#include <stdexcept>
#include <string_view>

struct BayerPattern {
    std::array<std::uint8_t, 4> colors{};
    std::array<double, 4> black{};
    std::uint32_t phase = 0;
};

inline BayerPattern readBayerPattern(LibRaw &decoder)
{
    const auto &data = decoder.imgdata;
    BayerPattern pattern;
    // LibRaw's Bayer filter word already describes the active area's origin.
    // Check all of its rows before collapsing them to the two-row DNG pattern.
    for (int row = 0; row < 8; ++row)
        for (int col = 0; col < 2; ++col)
        {
            const int channel = decoder.COLOR(row, col);
            if (channel < 0 || channel >= 4)
                throw std::runtime_error("Unbekannte RAW-Farbfilteranordnung.");
            const auto color = std::string_view("RGB").find(data.idata.cdesc[channel]);
            if (color == std::string_view::npos)
                throw std::runtime_error("Unbekannter RAW-Farbfilter.");
            const int index = (row % 2) * 2 + col;
            if (row < 2)
            {
                pattern.colors[index] = static_cast<std::uint8_t>(color);
                pattern.black[index] = double(data.color.black) + data.color.cblack[channel];
            }
            else if (pattern.colors[index] != color)
                throw std::runtime_error("Dieses RAW-Farbfiltermuster wird nicht unterstützt.");
        }
    constexpr std::array<std::array<std::uint8_t, 4>, 4> patterns{
        {{1, 0, 2, 1}, {0, 1, 1, 2}, {2, 1, 1, 0}, {1, 2, 0, 1}}};
    const auto phase = std::find(patterns.begin(), patterns.end(), pattern.colors);
    if (phase == patterns.end())
        throw std::runtime_error("Dieses RAW-Farbfiltermuster wird nicht unterstützt.");
    pattern.phase = static_cast<std::uint32_t>(phase - patterns.begin());
    return pattern;
}
