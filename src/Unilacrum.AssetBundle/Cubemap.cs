// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.IO;
using System.Runtime.InteropServices;
using Float16 = BCnEncoder.Shared.Half;

namespace Unilacrum.AssetBundle
{
    public static partial class PrefabBundleWriter
    {
        // AvatarTexture with type Cubemap binds a bottom-up equirectangular
        // SceneTexture. Each player face includes its own complete mip chain.
        static int CubeLevels(SceneTexture image)
        {
            int size = image.Height;
            if (image.Width != 2 * size || (size & (size - 1)) != 0)
                throw new InvalidDataException("Expected a power-of-two 2:1 cubemap panorama.");
            int levels = 1;
            while (size > 1 && levels < image.MipCount) { size >>= 1; levels++; }
            return levels;
        }

        static PackedTexture PackCube(SceneTexture source, AvatarProfile? profile, TextureBlockFormat format,
            ReadOnlySpan<byte> rgbaHalf = default)
        {
            bool hdr = !rgbaHalf.IsEmpty;
            int pixelSize = hdr ? 8 : 4;
            var panorama = hdr ? rgbaHalf : source.Rgba32;
            int levels = CubeLevels(source);
            int size = source.Height;
            int bytes = 0;
            for (int n = size, i = 0; i < levels; n >>= 1, i++) bytes = checked(bytes + n * n * pixelSize);
            int stride = format == 0 ? bytes : TextureBlockEncoder.ByteCount(size, size, levels, format);
            var output = new byte[checked(6 * stride)];
            var pixels = new byte[bytes];
            for (int face = 0; face < 6; face++)
            {
                int offset = 0;
                for (int n = size, i = 0; i < levels; n >>= 1, i++)
                {
                    ProjectFace(panorama.Slice(2 * offset, 2 * pixelSize * n * n), pixels.AsSpan(offset), face, n, hdr);
                    offset += n * n * pixelSize;
                }
                var data = pixels;
                if (format != 0)
                {
                    var image = new SceneDocument().AddTexture("face", source.Name, size, size, pixels, levels, source.Linear);
                    data = (profile?.EncodeTexture ?? EncodeTexture)(image, format, false);
                    if (data.Length != stride) throw new InvalidDataException("Incorrect compressed cubemap face length.");
                }
                data.CopyTo(output, face * stride);
            }
            return new PackedTexture(format, output, hdr);
        }

        static void ProjectFace(ReadOnlySpan<byte> src, Span<byte> dst, int face, int n, bool hdr)
        {
            var linear = MemoryMarshal.Cast<byte, Float16>(src);
            var half = MemoryMarshal.Cast<byte, Float16>(dst);
            // Player rows start at the top. The importer samples on the integer grid,
            // clamping the panorama edges at the -Z seam and at the poles.
            int width = n * 2;
            for (int row = 0; row < n; row++)
            for (int col = 0; col < n; col++)
            {
                float u = 2f * col / n - 1, v = 2f * row / n - 1;
                var (x, y, z) = face switch
                {
                    0 => (1f, -v, -u), 1 => (-1f, -v, u),
                    2 => (u, 1f, v), 3 => (u, -1f, -v),
                    4 => (u, -v, 1f), _ => (-u, -v, -1f)
                };
                float longitude = x == 0 && z == 0 ? .5f : MathF.Atan2(x == 0 ? 0f : x, z) / MathF.PI;
                float s = Math.Clamp(n * (1 + longitude), 0, width - 1);
                float t = Math.Clamp(n * (.5f + MathF.Atan2(y, MathF.Sqrt(x * x + z * z)) / MathF.PI), 0, n - 1);
                int left = (int)s, low = (int)t;
                float a = s - left, b = t - low;
                int x1 = Math.Min(left + 1, width - 1);
                int bottom = low * width, top = Math.Min(low + 1, n - 1) * width;
                for (int c = 0; c < 4; c++)
                {
                    int i = 4 * (bottom + left) + c, j = 4 * (bottom + x1) + c;
                    int k = 4 * (top + left) + c, l = 4 * (top + x1) + c;
                    int at = 4 * (row * n + col) + c;
                    if (hdr)
                    {
                        float lo = (float)linear[i] * (1 - a) + (float)linear[j] * a;
                        float hi = (float)linear[k] * (1 - a) + (float)linear[l] * a;
                        half[at] = new Float16(lo * (1 - b) + hi * b);
                    }
                    else
                    {
                        float lo = src[i] * (1 - a) + src[j] * a;
                        float hi = src[k] * (1 - a) + src[l] * a;
                        dst[at] = (byte)(lo * (1 - b) + hi * b + .5f);
                    }
                }
            }
        }
    }
}
