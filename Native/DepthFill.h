#pragma once
#include <algorithm>
#include <cstdint>

// Use a small central patch in each eye. Ignore clear pixels and reject isolated specks.
inline float focusDistance(const uint8_t* src, int width, int height) {
    uint8_t codes[18];
    int n = 0;
    for (int eye = 0; eye < 2; ++eye)
        for (int y = height/2-1; y <= height/2+1; ++y)
            for (int x = width/2-1; x <= width/2+1; ++x) {
                if (x < 0 || y < 0 || x >= width || y >= height) continue;
                auto code = src[(2*y+eye)*width+x];
                if (code) codes[n++] = code;
            }
    if (n < 3) return 0;
    std::sort(codes,codes+n);
    return 64.f/codes[n/2];
}

// Read only the measured map. A repaired sample must not seed another repair.
// The four closest grid centres are one cell away (two video pixels at 50%).
inline void fillDepthNeighbours(const uint8_t* src, uint8_t* dst, int eyeWidth, int height) {
    const int stride = eyeWidth * 2;
    for (int y = 0; y < height; ++y) {
        for (int eye = 0; eye < 2; ++eye) {
            const auto* row = src + y * stride + eye * eyeWidth;
            auto* out = dst + y * stride + eye * eyeWidth;
            for (int x = 0; x < eyeWidth; ++x) {
                auto d = row[x];
                if (!d) {
                    // For equidistant samples prefer the nearer visible surface.
                    if (x > 0) d = row[x-1];
                    if (x+1 < eyeWidth) d = std::max(d,row[x+1]);
                    if (y > 0) d = std::max(d,row[x-stride]);
                    if (y+1 < height) d = std::max(d,row[x+stride]);
                }
                out[x] = d;
            }
        }
    }
}
