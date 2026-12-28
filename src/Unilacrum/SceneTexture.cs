// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using Google.Protobuf;

namespace Unilacrum
{
    public enum TextureWrap { Repeat, Clamp, Mirror, MirrorOnce }
    public enum TextureFilter { Point, Bilinear, Trilinear }

    /// <summary>Decoded RGBA8 mip levels and sampler settings, independent of the source file.</summary>
    public sealed class SceneTexture
    {
        private readonly Wire.Texture2D data;
        public string Id => data.Id;
        public string Name => data.Name;
        public int Width => data.Width;
        public int Height => data.Height;
        public int MipCount => data.MipCount;
        public bool Linear => data.Linear;
        public TextureWrap WrapU => (TextureWrap)data.WrapU;
        public TextureWrap WrapV => (TextureWrap)data.WrapV;
        public TextureFilter Filter => (TextureFilter)data.Filter;
        public int Aniso => data.Aniso;
        public float MipBias => data.MipBias;
        public ReadOnlySpan<byte> Rgba32 => data.Rgba32.Span;

        internal SceneTexture(Wire.Texture2D image)
        {
            data = image;
            if (Width <= 0 || Height <= 0 || MipCount <= 0 ||
                !Enum.IsDefined(typeof(TextureWrap), WrapU) || !Enum.IsDefined(typeof(TextureWrap), WrapV) ||
                !Enum.IsDefined(typeof(TextureFilter), Filter) || Aniso < 0 || Aniso > 16 || !float.IsFinite(MipBias))
                throw new InvalidDataException("Invalid texture dimensions or sampler.");
            int w = Width, h = Height;
            long pixels = 0;
            for (int i = 0; i < MipCount; i++)
            {
                pixels += (long)w * h;
                if (pixels > ScenePackage.LargeSceneLimit / 4 || (w == 1 && h == 1 && i + 1 < MipCount))
                    throw new InvalidDataException("Invalid texture mip chain.");
                w = Math.Max(1, w / 2);
                h = Math.Max(1, h / 2);
            }
            if (pixels * 4 != Rgba32.Length) throw new InvalidDataException("Incorrect RGBA32 byte count.");
        }
    }

    public sealed partial class SceneDocument
    {
        private readonly Dictionary<string, SceneTexture> textures = new();
        public IReadOnlyDictionary<string, SceneTexture> Textures => new ReadOnlyDictionary<string, SceneTexture>(textures);

        /// <summary>Attach pixels to a texture binding ID. Supply mip levels largest first, bottom row first.</summary>
        public SceneTexture AddTexture(string id, string name, int width, int height, ReadOnlySpan<byte> rgba32,
            int mipCount = 1, bool linear = false, TextureWrap wrapU = TextureWrap.Repeat,
            TextureWrap wrapV = TextureWrap.Repeat, TextureFilter filter = TextureFilter.Bilinear,
            int aniso = 1, float mipBias = 0)
        {
            if (rgba32.Length > ScenePackage.LargeSceneLimit) throw new InvalidDataException("Texture is too large.");
            return AddFrozenTexture(id, name, width, height, ByteString.CopyFrom(rgba32), mipCount, linear,
                wrapU, wrapV, filter, aniso, mipBias);
        }

        internal SceneTexture AddFrozenTexture(string id, string name, int width, int height, ByteString rgba32,
            int mipCount = 1, bool linear = false, TextureWrap wrapU = TextureWrap.Repeat,
            TextureWrap wrapV = TextureWrap.Repeat, TextureFilter filter = TextureFilter.Bilinear,
            int aniso = 1, float mipBias = 0)
        {
            if (rgba32.Length > ScenePackage.LargeSceneLimit) throw new InvalidDataException("Texture is too large.");
            var data = new Wire.Texture2D
            {
                Id = id, Name = name, Width = width, Height = height, Rgba32 = rgba32,
                MipCount = mipCount, Linear = linear, WrapU = (int)wrapU, WrapV = (int)wrapV,
                Filter = (int)filter, Aniso = aniso, MipBias = mipBias
            };
            var image = Register(textures, id, new SceneTexture(data));
            Data.Textures.Add(data);
            if (Manifest.Minor < 36) Manifest.Minor = 36;
            return image;
        }
    }
}
