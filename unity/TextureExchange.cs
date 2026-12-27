// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using UnityEngine;

namespace Unilacrum.Unity
{
    public static partial class UnityScene
    {
        /// <summary>Copies all readable mip levels to RGBA32 without changing the source importer.</summary>
        public static SceneTexture CaptureTexture(SceneDocument scene, string bindingId, Texture2D source)
        {
            if (scene == null) throw new ArgumentNullException(nameof(scene));
            if (!source || !source.isReadable)
                throw new ArgumentException("Supply a readable Texture2D.", nameof(source));
            long size = 0;
            for (int mip = 0; mip < source.mipmapCount; mip++)
                size += 4L * Math.Max(1, source.width >> mip) * Math.Max(1, source.height >> mip);
            if (size > ScenePackage.LargeSceneLimit) throw new ArgumentException("Texture is too large.", nameof(source));
            var rgba = new byte[(int)size];
            int cursor = 0;
            for (int mip = 0; mip < source.mipmapCount; mip++)
                foreach (var pixel in source.GetPixels32(mip))
                {
                    rgba[cursor++] = pixel.r;
                    rgba[cursor++] = pixel.g;
                    rgba[cursor++] = pixel.b;
                    rgba[cursor++] = pixel.a;
                }
            return scene.AddTexture(bindingId, source.name, source.width, source.height, rgba, source.mipmapCount,
                !source.isDataSRGB, (TextureWrap)source.wrapModeU, (TextureWrap)source.wrapModeV,
                (TextureFilter)source.filterMode, source.anisoLevel, source.mipMapBias);
        }

        /// <summary>Creates a caller-owned, readable RGBA32 texture with the supplied mip levels.</summary>
        public static Texture2D CreateTexture(SceneTexture image)
        {
            if (image == null) throw new ArgumentNullException(nameof(image));
            var result = new Texture2D(image.Width, image.Height, TextureFormat.RGBA32, image.MipCount, image.Linear);
            try
            {
                result.name = image.Name;
                result.wrapModeU = (TextureWrapMode)image.WrapU;
                result.wrapModeV = (TextureWrapMode)image.WrapV;
                result.filterMode = (FilterMode)image.Filter;
                result.anisoLevel = image.Aniso;
                result.mipMapBias = image.MipBias;
                result.LoadRawTextureData(image.Rgba32.ToArray());
                result.Apply(false, false);
                return result;
            }
            catch
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(result);
                else UnityEngine.Object.DestroyImmediate(result);
                throw;
            }
        }
    }
}
