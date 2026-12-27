// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.IO;
using System.Numerics;

namespace Unilacrum
{
    public sealed class SceneTextureBinding
    {
        public string Id { get; }
        public string Property { get; }
        public bool IsNormalMap => Property is "Bump" or "NormalMap";
        public string FileName { get; }
        public string UVSet { get; }
        public Matrix3x2 UVToTexture { get; }
        public Matrix3x2 MaterialUVTransform { get; }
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
            UVToTexture = MaterialUVTransform = uvToTexture;
            ClampU = clampU;
            ClampV = clampV;
            Embedded = embedded;
        }

        public SceneTextureBinding(string id, string property, string fileName, string uvSet,
            Matrix3x2 uvToTexture, Vector4 materialScaleOffset,
            bool clampU = false, bool clampV = false, bool embedded = false)
            : this(id, property, fileName, uvSet, uvToTexture, clampU, clampV, embedded)
        {
            var v = materialScaleOffset;
            if (!float.IsFinite(v.X) || !float.IsFinite(v.Y) || !float.IsFinite(v.Z) || !float.IsFinite(v.W))
                throw new InvalidDataException("Invalid material texture scale or offset.");
            MaterialUVTransform = new Matrix3x2(v.X, 0, 0, v.Y, v.Z, v.W);
        }

        internal Wire.TextureBinding ToWire()
        {
            var data = new Wire.TextureBinding
            {
                Id = Id, Property = Property, FileName = FileName, UvSet = UVSet,
                UvToTexture = { UVToTexture.M11, UVToTexture.M12, UVToTexture.M21, UVToTexture.M22,
                    UVToTexture.M31, UVToTexture.M32 },
                ClampU = ClampU, ClampV = ClampV, Embedded = Embedded
            };
            var m = MaterialUVTransform;
            if (m != UVToTexture) data.MaterialScaleOffset.Add(new[] { m.M11, m.M22, m.M31, m.M32 });
            return data;
        }

        internal static SceneTextureBinding FromWire(Wire.TextureBinding data)
        {
            var m = data.UvToTexture;
            if (m.Count != 6) throw new InvalidDataException("Expected a 2D affine UV transform.");
            var matrix = new Matrix3x2(m[0], m[1], m[2], m[3], m[4], m[5]);
            var v = data.MaterialScaleOffset;
            if (v.Count == 0)
                return new SceneTextureBinding(data.Id, data.Property, data.FileName, data.UvSet,
                    matrix, data.ClampU, data.ClampV, data.Embedded);
            if (v.Count != 4) throw new InvalidDataException("Expected material texture scale and offset.");
            return new SceneTextureBinding(data.Id, data.Property, data.FileName, data.UvSet,
                matrix, new Vector4(v[0], v[1], v[2], v[3]), data.ClampU, data.ClampV, data.Embedded);
        }
    }
}
