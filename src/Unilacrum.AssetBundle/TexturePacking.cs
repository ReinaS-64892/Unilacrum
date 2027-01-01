// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Unilacrum.AssetBundle
{
    public static partial class PrefabBundleWriter
    {
        internal readonly struct PackedTexture
        {
            internal readonly TextureBlockFormat Format;
            internal readonly byte[]? Data;
            internal readonly bool Half;
            internal PackedTexture(TextureBlockFormat format, byte[] data, bool half = false) =>
                (Format, Data, Half) = (format, data, half);
        }

        // Only encode resources actually selected by PrefabPlan. Avoid modifying
        // the source SceneDocument, including when two builds share its pixels.
        static Dictionary<string, PackedTexture>? PackTextures(PrefabPlan plan,
            IReadOnlyDictionary<string, SceneTexture> images, SceneNode root, AvatarProfile? profile)
        {
            bool mobile = plan.Target.IsMobile();
            if ((!mobile && profile == null) || plan.Textures.Count == 0) return null;
            bool compress = profile?.CompressTextures ?? mobile;
            bool NeedsPacking(ObjectSnapshot? s) => compress || s?.TypeName == "Cubemap" ||
                s?.Fields.Any(f => f.Name == "rgbaHalf") == true;
            var snapshots = root.Snapshots;
            if (!compress && !plan.Textures.Keys.Any(id =>
                snapshots.TryGetValue("AvatarTexture." + id, out var s) && NeedsPacking(s))) return null;
            var keys = plan.Textures.Keys.OrderByDescending(id => images[id].Rgba32.Length).ToArray();
            var result = new PackedTexture[keys.Length];
            void Pack(int i)
            {
                var id = keys[i];
                snapshots.TryGetValue("AvatarTexture." + id, out var settings);
                if (NeedsPacking(settings))
                    result[i] = PackTexture(images[id], settings, profile, plan.Target);
            }
            // Propagate the native encoder diagnostic directly to CLI callers.
            if (mobile && !TextureBlockEncoder.NativeAvailable && profile?.EncodeTexture == null)
            {
                for (int i = 0; i < keys.Length; i++) Pack(i);
            }
            else Parallel.For(0, keys.Length, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, Pack);
            var table = new Dictionary<string, PackedTexture>(keys.Length, StringComparer.Ordinal);
            for (int i = 0; i < keys.Length; i++) table.Add(keys[i], result[i]);
            return table;
        }

        internal static PackedTexture PackTexture(SceneTexture image, ObjectSnapshot? settings, AvatarProfile? profile,
            BundleTarget platform = BundleTarget.StandaloneWindows64)
        {
            bool cube = settings?.TypeName == "Cubemap";
            if (settings?.Fields.SingleOrDefault(f => f.Name == "rgbaHalf") is { } hdr)
            {
                var pixels = hdr.GetValue<ReadOnlyMemory<byte>>();
                if (!image.Linear || pixels.Length != 2L * image.Rgba32.Length)
                    throw new InvalidDataException("Invalid linear RGBAHalf mip chain.");
                return cube ? PackCube(image, profile, default, pixels.Span) : new PackedTexture(default, pixels.ToArray(), true);
            }
            bool mobile = platform.IsMobile();
            if (cube && (profile?.CompressTextures == false || (!mobile && image.Height % 4 != 0)))
                return PackCube(image, profile, default);
            // D3D11 needs a block-aligned base level. Smaller mips still use a
            // complete block, including the final 1x1 level.
            if (!mobile && (image.Width | image.Height) % 4 != 0) return default;
            var hint = settings?.Fields.SingleOrDefault(f => f.Name == "m_TextureFormat");
            int target = hint == null ? -1 : CapturedInt(hint);
            bool normal = settings?.Fields.SingleOrDefault(f => f.Name == "normalMap")?.GetValue<bool>() == true;
            TextureBlockFormat format;
            if (mobile)
            {
                // Unity's legacy RGBA ASTC importer values use the same LDR blocks.
                format = target switch
                {
                    -1 => TextureBlockFormat.Astc6x6,
                    >= 48 and <= 53 => (TextureBlockFormat)target,
                    >= 54 and <= 59 => (TextureBlockFormat)(target - 6),
                    _ => default
                };
                if (format == 0) return cube ? PackCube(image, profile, default) : default;
            }
            else switch (target)
            {
                case -1:
                    format = normal || !Opaque(image.Rgba32) ? TextureBlockFormat.BC3 : TextureBlockFormat.BC1;
                    break;
                case 28: format = TextureBlockFormat.BC1; break; // Crunch import, write ordinary player blocks
                case 29: format = TextureBlockFormat.BC3; break;
                case 10: case 11: case 12: case 25: case 26: case 27:
                    format = (TextureBlockFormat)target;
                    break;
                default: return cube ? PackCube(image, profile, default) : default; // Raw or unsupported target, including mobile formats.
            }
            if (cube) return PackCube(image, profile, format);
            // The importer supplies ordinary RGB normals. Captured player data
            // (already packed into alpha/green) does not carry this marker.
            bool dxt5nm = normal && format == TextureBlockFormat.BC3;
            byte[] data = (profile?.EncodeTexture ?? EncodeTexture)(image, format, dxt5nm);
            if (data.Length != TextureBlockEncoder.ByteCount(image.Width, image.Height, image.MipCount, format))
                throw new InvalidDataException("Incorrect compressed texture size.");
            return new PackedTexture(format, data);
        }

        static bool Opaque(ReadOnlySpan<byte> pixels)
        {
            for (int i = 3; i < pixels.Length; i += 4)
                if (pixels[i] != 255) return false;
            return true;
        }

        internal static byte[] EncodeTexture(SceneTexture image, TextureBlockFormat format, bool dxt5nm)
        {
            var pixels = image.Rgba32;
            if (dxt5nm)
            {
                var data = pixels.ToArray();
                for (int i = 0; i < data.Length; i += 4)
                {
                    data[i + 3] = data[i];
                    data[i] = data[i + 2] = 255;
                }
                pixels = data;
            }
            return TextureBlockEncoder.Encode(pixels, image.Width, image.Height, image.MipCount, format, !image.Linear);
        }
    }
}
