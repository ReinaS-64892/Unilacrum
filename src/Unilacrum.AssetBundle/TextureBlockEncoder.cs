// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.IO;
using System.Runtime.InteropServices;
using BCnEncoder.Encoder;
using BCnEncoder.Shared;

namespace Unilacrum.AssetBundle
{
    /// <summary>Player texture format numbers for independently encoded LDR blocks.</summary>
    public enum TextureBlockFormat
    {
        BC1 = 10, BC2 = 11, BC3 = 12, BC7 = 25, BC4 = 26, BC5 = 27,
        Astc4x4 = 48, Astc5x5, Astc6x6, Astc8x8, Astc10x10, Astc12x12
    }

    /// <summary>Encode tightly packed RGBA8 levels in their existing order. No resampling,
    /// color conversion or container header. ASTC requires the optional native encoder.</summary>
    public static class TextureBlockEncoder
    {
        const string Library = "unilacrum_texture";
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
        static extern int ulac_texture_version();

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
        static extern unsafe int ulac_texture_encode(TextureBlockFormat format, int srgb, int width, int height,
            byte* src, int srcLength, byte* dest, int destLength);

        static readonly Lazy<bool> Native = new(() =>
        {
            try { return ulac_texture_version() == 1; }
            catch (DllNotFoundException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
            catch (BadImageFormatException) { return false; }
        });

        public static bool NativeAvailable => Native.Value;

        static (int size, int bytes) Block(TextureBlockFormat format) => format switch
        {
            TextureBlockFormat.BC1 or TextureBlockFormat.BC4 => (4, 8),
            TextureBlockFormat.BC2 or TextureBlockFormat.BC3 or TextureBlockFormat.BC5 or
                TextureBlockFormat.BC7 or TextureBlockFormat.Astc4x4 => (4, 16),
            TextureBlockFormat.Astc5x5 => (5, 16),
            TextureBlockFormat.Astc6x6 => (6, 16),
            TextureBlockFormat.Astc8x8 => (8, 16),
            TextureBlockFormat.Astc10x10 => (10, 16),
            TextureBlockFormat.Astc12x12 => (12, 16),
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };

        static int LevelSize(int w, int h, int size, int bytes) =>
            checked(((w - 1) / size + 1) * ((h - 1) / size + 1) * bytes);

        public static int ByteCount(int width, int height, int levels, TextureBlockFormat format) =>
            Measure(width, height, levels, format).encoded;

        static (int encoded, int rgba) Measure(int width, int height, int levels, TextureBlockFormat format)
        {
            var (size, bytes) = Block(format);
            if (width <= 0 || height <= 0 || levels < 1)
                throw new ArgumentException("Expected positive dimensions and mip count.");
            int encoded = 0, rgba = 0;
            for (int i = 0; i < levels; ++i)
            {
                rgba = checked(rgba + width * height * 4);
                encoded = checked(encoded + LevelSize(width, height, size, bytes));
                if (width == 1 && height == 1 && i + 1 != levels)
                    throw new ArgumentException("Too many mip levels.", nameof(levels));
                width = Math.Max(1, width / 2);
                height = Math.Max(1, height / 2);
            }
            return (encoded, rgba);
        }

        public static byte[] Encode(ReadOnlySpan<byte> pixels, int width, int height, int levels,
            TextureBlockFormat format, bool srgb) => Encode(pixels, width, height, levels, format, srgb, NativeAvailable);

        internal static unsafe byte[] Encode(ReadOnlySpan<byte> pixels, int width, int height, int levels,
            TextureBlockFormat format, bool srgb, bool native)
        {
            var (total, input) = Measure(width, height, levels, format);
            if (pixels.Length != input) throw new InvalidDataException("Unexpected RGBA mip chain size.");
            var (size, bytes) = Block(format);
            BcEncoder? encoder = null;
            if (!native)
            {
                encoder = new BcEncoder(format switch
                {
                    TextureBlockFormat.BC1 => CompressionFormat.Bc1WithAlpha,
                    TextureBlockFormat.BC2 => CompressionFormat.Bc2,
                    TextureBlockFormat.BC3 => CompressionFormat.Bc3,
                    TextureBlockFormat.BC4 => CompressionFormat.Bc4,
                    TextureBlockFormat.BC5 => CompressionFormat.Bc5,
                    TextureBlockFormat.BC7 => CompressionFormat.Bc7,
                    _ => throw new NotSupportedException("ASTC compression requires the Unilacrum native texture library.")
                });
                encoder.OutputOptions.GenerateMipMaps = false;
                encoder.Options.IsParallel = false; // The bundle writer schedules images.
            }
            var result = new byte[total];
            int offset = 0;
            for (int i = 0; i < levels; ++i)
            {
                var level = pixels.Slice(0, width * height * 4);
                int length = LevelSize(width, height, size, bytes);
                if (encoder != null)
                {
                    var data = encoder.EncodeToRawBytes(level, width, height, PixelFormat.Rgba32);
                    if (data.Length != 1 || data[0].Length != length)
                        throw new InvalidDataException("Incorrect encoded texture level size.");
                    data[0].CopyTo(result, offset);
                }
                else
                {
                    fixed (byte* src = level)
                    fixed (byte* dest = &result[offset])
                    {
                        int code = ulac_texture_encode(format, srgb ? 1 : 0, width, height,
                            src, level.Length, dest, length);
                        if (code != 0) throw new InvalidDataException($"Encoding {format} mip {i} failed ({code}).");
                    }
                }
                pixels = pixels.Slice(level.Length);
                offset += length;
                width = Math.Max(1, width / 2);
                height = Math.Max(1, height / 2);
            }
            return result;
        }
    }
}
