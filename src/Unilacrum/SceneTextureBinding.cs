using System;
using System.IO;
using System.Numerics;

namespace Unilacrum
{
    public sealed class SceneTextureBinding
    {
        public string Id { get; }
        public string Property { get; }
        public string FileName { get; }
        public string UVSet { get; }
        public Matrix3x2 UVToTexture { get; }
        public bool ClampU { get; }
        public bool ClampV { get; }
        public bool Embedded { get; }

        public SceneTextureBinding(string id, string property, string fileName, string uvSet,
            Matrix3x2 uvToTexture, bool clampU = false, bool clampV = false, bool embedded = false)
        {
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(property) ||
                fileName == null || uvSet == null || fileName is "." or ".." ||
                fileName.IndexOfAny(new[] { '/', '\\', ':', '\0' }) >= 0 ||
                !float.IsFinite(uvToTexture.M11) || !float.IsFinite(uvToTexture.M12) ||
                !float.IsFinite(uvToTexture.M21) || !float.IsFinite(uvToTexture.M22) ||
                !float.IsFinite(uvToTexture.M31) || !float.IsFinite(uvToTexture.M32))
                throw new InvalidDataException("Invalid texture binding.");
            Id = id;
            Property = property;
            FileName = fileName;
            UVSet = uvSet;
            UVToTexture = uvToTexture;
            ClampU = clampU;
            ClampV = clampV;
            Embedded = embedded;
        }

        internal Wire.TextureBinding ToWire() => new Wire.TextureBinding
        {
            Id = Id, Property = Property, FileName = FileName, UvSet = UVSet,
            UvToTexture = { UVToTexture.M11, UVToTexture.M12, UVToTexture.M21, UVToTexture.M22,
                UVToTexture.M31, UVToTexture.M32 },
            ClampU = ClampU, ClampV = ClampV, Embedded = Embedded
        };

        internal static SceneTextureBinding FromWire(Wire.TextureBinding data)
        {
            var m = data.UvToTexture;
            if (m.Count != 6) throw new InvalidDataException("Expected a 2D affine UV transform.");
            return new SceneTextureBinding(data.Id, data.Property, data.FileName, data.UvSet,
                new Matrix3x2(m[0], m[1], m[2], m[3], m[4], m[5]), data.ClampU, data.ClampV, data.Embedded);
        }
    }
}
