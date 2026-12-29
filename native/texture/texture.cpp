// SPDX-License-Identifier: AGPL-3.0-or-later
#include <algorithm>
#include <cstdint>
#include <cstring>
#include <memory>
#include <astcenc.h>
#include "BC.h"

#ifdef _WIN32
#define PUBLIC extern "C" __declspec(dllexport)
#else
#define PUBLIC extern "C" __attribute__((visibility("default")))
#endif

using namespace DirectX;

PUBLIC int ulac_texture_version() noexcept { return 1; }

// One level, in the caller's row order and color space. Validate byte counts on
// both sides of the ABI. Format numbers are the TextureBlockFormat values.
PUBLIC int ulac_texture_encode(int format, int srgb, int width, int height,
    const uint8_t* src, int srcLength, uint8_t* dst, int dstLength) noexcept
{
    if (!src || !dst || width <= 0 || height <= 0 || srcLength <= 0 ||
        int64_t(width) * height != srcLength / 4 || srcLength % 4)
        return -1;
    try
    {
        if (format >= 48 && format <= 53)
        {
            constexpr unsigned sizes[] = { 4, 5, 6, 8, 10, 12 };
            const unsigned size = sizes[format - 48];
            if (int64_t((width + size - 1) / size) * ((height + size - 1) / size) * 16 != dstLength)
                return -1;
            astcenc_config config{};
            auto status = astcenc_config_init(srgb ? ASTCENC_PRF_LDR_SRGB : ASTCENC_PRF_LDR,
                size, size, 1, ASTCENC_PRE_FAST, 0, &config);
            if (status != ASTCENC_SUCCESS) return status;
            astcenc_context* ptr = nullptr;
            status = astcenc_context_alloc(&config, 1, &ptr, nullptr);
            if (status != ASTCENC_SUCCESS) return status;
            std::unique_ptr<astcenc_context, decltype(&astcenc_context_free)> ctx(ptr, astcenc_context_free);
            // The encoder's image type is shared with the decoder. Compression
            // only reads this slice (no preprocess flags are set).
            void* slice = const_cast<uint8_t*>(src);
            astcenc_image image{unsigned(width), unsigned(height), 1, ASTCENC_TYPE_U8, &slice};
            const astcenc_swizzle rgba{ASTCENC_SWZ_R, ASTCENC_SWZ_G, ASTCENC_SWZ_B, ASTCENC_SWZ_A};
            return astcenc_compress_image(ctx.get(), &image, &rgba, dst, dstLength, 0);
        }

        const int bytes = format == 10 || format == 26 ? 8 : 16;
        if (int64_t((width + 3) / 4) * ((height + 3) / 4) * bytes != dstLength)
            return -1;
        for (int y = 0; y < height; y += 4)
        for (int x = 0; x < width; x += 4)
        {
            XMVECTOR block[16];
            for (int j = 0; j < 4; ++j)
            {
                const auto row = src + 4 * width * std::min(y + j, height - 1);
                for (int i = 0; i < 4; ++i)
                {
                    PackedVector::XMUBYTEN4 pixel;
                    std::memcpy(&pixel, row + 4 * std::min(x + i, width - 1), 4);
                    block[4 * j + i] = PackedVector::XMLoadUByteN4(&pixel);
                }
            }
            const auto flags = srgb ? BC_FLAGS_NONE : BC_FLAGS_UNIFORM;
            switch (format)
            {
            case 10: D3DXEncodeBC1(dst, block, 0.5f, flags); break;
            case 11: D3DXEncodeBC2(dst, block, flags); break;
            case 12: D3DXEncodeBC3(dst, block, flags); break;
            case 25: D3DXEncodeBC7(dst, block, BC_FLAGS_FORCE_BC7_MODE6); break;
            case 26: D3DXEncodeBC4U(dst, block, flags); break;
            case 27: D3DXEncodeBC5U(dst, block, flags); break;
            default: return -2;
            }
            dst += bytes;
        }
        return 0;
    }
    catch (...) { return -3; }
}
