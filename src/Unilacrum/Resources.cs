// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Numerics;
using System.Linq;
using Google.Protobuf.Collections;

namespace Unilacrum
{
    public sealed class SceneMesh
    {
        private readonly IReadOnlyList<Vector2>?[] uvChannels = new IReadOnlyList<Vector2>[8];

        public string Id { get; }
        public string Name { get; }
        public IReadOnlyList<Vector3> Vertices { get; }
        public IReadOnlyList<int> Triangles { get; }
        public IReadOnlyList<int> SubMeshIndexCounts { get; }
        public bool IsReadable { get; }
        public bool Uses32BitIndices { get; }
        public IReadOnlyList<int> QuadSubMeshes { get; }
        public IReadOnlyList<Vector3> Normals { get; }
        public IReadOnlyList<Vector4> Tangents { get; }
        public IReadOnlyList<Vector4> Colors { get; }
        public IReadOnlyList<Vector2> UV0 => GetUVs(0);

        public IReadOnlyList<Vector2> GetUVs(int channel)
        {
            if (channel < 0 || channel >= uvChannels.Length)
                throw new ArgumentOutOfRangeException(nameof(channel));
            return uvChannels[channel] ?? Array.Empty<Vector2>();
        }

        internal uint RequiredMinor { get; }

        internal SceneMesh(Wire.Mesh data)
        {
            Id = data.Id;
            Name = data.HasName ? data.Name : Id;
            var xyz = data.Vertices;
            bool empty = xyz.Count == 0 && data.Triangles.Count == 0;
            if (!empty && (xyz.Count < 9 || xyz.Count % 3 != 0 ||
                data.Triangles.Count == 0 || data.Triangles.Count % 3 != 0))
                throw new InvalidDataException($"Invalid triangle mesh '{Id}'.");
            var vertices = new Vector3[xyz.Count / 3];
            for (int i = 0; i < xyz.Count; i += 3)
            {
                var v = new Vector3(xyz[i], xyz[i+1], xyz[i+2]);
                if (!float.IsFinite(v.X) || !float.IsFinite(v.Y) || !float.IsFinite(v.Z))
                    throw new InvalidDataException($"Non-finite vertex in '{Id}'.");
                vertices[i / 3] = v;
            }
            foreach (int index in data.Triangles)
                if (index < 0 || index >= vertices.Length)
                    throw new InvalidDataException($"Invalid index {index} in '{Id}'.");
            Vertices = Array.AsReadOnly(vertices);
            Triangles = new ReadOnlyCollection<int>(data.Triangles);
            SubMeshIndexCounts = ReadSubMeshes(data.SubMeshIndexCounts);
            Normals = ReadChannel(data.Normals, 3, "normals", (values, i) =>
                new Vector3(values[i], values[i + 1], values[i + 2]));
            Tangents = ReadChannel(data.Tangents, 4, "tangents", (values, i) =>
                new Vector4(values[i], values[i + 1], values[i + 2], values[i + 3]));
            Colors = ReadChannel(data.Colors, 4, "colors", (values, i) =>
                new Vector4(values[i], values[i + 1], values[i + 2], values[i + 3]));
            uvChannels[0] = ReadUVs(data.Uv0, 0);
            foreach (var uv in data.AdditionalUvs)
            {
                if (uv.Channel == 0 || uv.Channel >= uvChannels.Length || uvChannels[uv.Channel] != null)
                    throw new InvalidDataException($"Invalid or duplicate UV channel {uv.Channel} in '{Id}'.");
                uvChannels[uv.Channel] = ReadUVs(uv.Values, uv.Channel);
            }
            QuadSubMeshes = new ReadOnlyCollection<int>(data.QuadSubMeshes);
            var quads = new HashSet<int>(QuadSubMeshes);
            int start = 0;
            for (int i = 0; i < SubMeshIndexCounts.Count; i++)
            {
                int count = SubMeshIndexCounts[i];
                if (quads.Remove(i))
                {
                    if (count == 0 || count % 6 != 0)
                        throw new InvalidDataException($"Incomplete quad in '{Id}'.");
                    for (int j = start; j < start + count; j += 6)
                        if (Triangles[j] != Triangles[j + 3] || Triangles[j + 2] != Triangles[j + 4])
                            throw new InvalidDataException($"Invalid quad diagonal in '{Id}'.");
                }
                start += count;
            }
            if (quads.Count != 0 || QuadSubMeshes.Distinct().Count() != QuadSubMeshes.Count)
                throw new InvalidDataException($"Invalid or duplicate quad submesh in '{Id}'.");
            IsReadable = !data.DiscardCpuData;
            Uses32BitIndices = data.Force32BitIndices || vertices.Length > ushort.MaxValue;
            RequiredMinor = data.HasName || data.DiscardCpuData || data.Force32BitIndices ? 58u :
                empty ? 54u : QuadSubMeshes.Count != 0 ? 53u :
                data.SubMeshIndexCounts.Count != 0 || data.AdditionalUvs.Count != 0 ? 8u :
                Normals.Count != 0 || Tangents.Count != 0 || Colors.Count != 0 || UV0.Count != 0 ? 7u : 1u;
        }

        private IReadOnlyList<int> ReadSubMeshes(RepeatedField<int> counts)
        {
            if (counts.Count == 0) return Array.AsReadOnly(new[] { Triangles.Count });
            int remaining = Triangles.Count;
            foreach (int count in counts)
            {
                if (count < 0 || count % 3 != 0 || count > remaining)
                    throw new InvalidDataException($"Invalid submesh index count {count} in '{Id}'.");
                remaining -= count;
            }
            if (remaining != 0)
                throw new InvalidDataException($"Submesh index counts do not cover all triangles in '{Id}'.");
            return new ReadOnlyCollection<int>(counts);
        }

        private IReadOnlyList<Vector2> ReadUVs(RepeatedField<float> values, uint channel) =>
            ReadChannel(values, 2, $"UV{channel}", (entries, i) => new Vector2(entries[i], entries[i + 1]));

        private IReadOnlyList<T> ReadChannel<T>(RepeatedField<float> values, int width, string channel,
            Func<RepeatedField<float>, int, T> read)
        {
            if (values.Count == 0) return Array.Empty<T>();
            if (values.Count % width != 0 || values.Count / width != Vertices.Count)
                throw new InvalidDataException($"Expected one {channel} entry per vertex in '{Id}'.");
            foreach (float value in values)
                if (!float.IsFinite(value))
                    throw new InvalidDataException($"Non-finite {channel} in '{Id}'.");
            var entries = new T[Vertices.Count];
            for (int i = 0; i < entries.Length; i++)
                entries[i] = read(values, i * width);
            return Array.AsReadOnly(entries);
        }
    }

    public enum SceneEmissionMode { Disabled, Realtime, Baked }

    public sealed class SceneMaterial
    {
        public string Id { get; }
        public Vector3 BaseColor { get; }
        public IReadOnlyList<SceneTextureBinding> Textures { get; }
        public float Opacity { get; }
        public bool IsTransparent { get; }
        public float? Smoothness { get; }
        public float? NormalScale { get; }
        public Vector4? EmissionColor { get; }
        public SceneEmissionMode EmissionMode { get; }
        public bool EmitsLight => EmissionMode != SceneEmissionMode.Disabled;
        public ResourceReference? External { get; }

        internal SceneMaterial(Wire.Material data, bool allowHdr = false)
        {
            Id = data.Id;
            Textures = Array.AsReadOnly(data.Textures.Select(SceneTextureBinding.FromWire).ToArray());
            Opacity = data.HasOpacity ? data.Opacity : 1;
            IsTransparent = data.ForceTransparent || Opacity < 1;
            if (!(Opacity >= 0 && Opacity <= 1)) throw new InvalidDataException("Invalid opacity.");
            if (data.HasNormalScale && (!float.IsFinite(data.NormalScale) || Textures.Count(t => t.IsNormalMap) != 1))
                throw new InvalidDataException($"Expected a finite scale and one normal map on '{Id}'.");
            if (Textures.Any(t => t.IsNormalMap)) NormalScale = data.HasNormalScale ? data.NormalScale : 1;
            if (data.HasSmoothness)
            {
                if (!float.IsFinite(data.Smoothness) || data.Smoothness < 0)
                    throw new InvalidDataException($"Invalid smoothness on '{Id}'.");
                Smoothness = data.Smoothness;
            }
            var emission = data.EmissionColor;
            if (emission.Count != 0)
            {
                if (emission.Count != 4 || emission.Any(v => !float.IsFinite(v) || v < 0))
                    throw new InvalidDataException($"Invalid emission color on '{Id}'.");
                EmissionColor = new Vector4(emission[0], emission[1], emission[2], emission[3]);
            }
            if (data.HasEmissionMode && (EmissionColor == null || data.EmissionMode > 2))
                throw new InvalidDataException($"Invalid emission mode on '{Id}'.");
            EmissionMode = data.HasEmissionMode ? (SceneEmissionMode)data.EmissionMode :
                EmissionColor is { } e && (e.X > 0 || e.Y > 0 || e.Z > 0)
                    ? SceneEmissionMode.Realtime : SceneEmissionMode.Disabled;
            if (data.External is { } link)
            {
                External = new ResourceReference(ComponentValue.Reference(link.FileId, link.Guid, link.Type));
                if (External.IsNull || External.IsLocal || link.Type < 0 || data.BaseColor.Count != 0 ||
                    data.HasOpacity || data.ForceTransparent || data.HasSmoothness || EmissionColor != null || Textures.Count != 0)
                    throw new InvalidDataException("Invalid external material.");
                return;
            }
            var rgb = data.BaseColor;
            if (rgb.Count != 3) throw new InvalidDataException($"Expected RGB on '{Id}'.");
            foreach (float channel in rgb)
                if (!float.IsFinite(channel) || channel < 0 || (!allowHdr && channel > 1))
                    throw new InvalidDataException($"Invalid RGB on '{Id}'.");
            BaseColor = new Vector3(rgb[0], rgb[1], rgb[2]);
        }
    }

    public sealed partial class SceneDocument
    {
        private readonly Dictionary<string, SceneMesh> meshes = new();
        private readonly Dictionary<string, SceneMaterial> materials = new();
        public IReadOnlyDictionary<string, SceneMesh> Meshes => new ReadOnlyDictionary<string, SceneMesh>(meshes);
        public IReadOnlyDictionary<string, SceneMaterial> Materials => new ReadOnlyDictionary<string, SceneMaterial>(materials);

        private static T Register<T>(Dictionary<string, T> table, string id, T value)
        {
            if (string.IsNullOrWhiteSpace(id) || !table.TryAdd(id, value))
                throw new InvalidDataException($"Empty or duplicate resource ID '{id}'.");
            return value;
        }

        private void LoadResources()
        {
            foreach (var image in Data.Textures)
                Register(textures, image.Id, new SceneTexture(image));
            if (Data.Textures.Count > 0 && Manifest.Minor < 36) Manifest.Minor = 36;
            foreach (var mesh in Data.Meshes)
            {
                var resource = Register(meshes, mesh.Id, new SceneMesh(mesh));
                if (resource.RequiredMinor >= 7 && Manifest.Minor < resource.RequiredMinor)
                    Manifest.Minor = resource.RequiredMinor;
            }
            foreach (var mat in Data.Materials)
            {
                Register(materials, mat.Id, new SceneMaterial(mat, Manifest.Minor >= 39));
                if (mat.ForceTransparent && Manifest.Minor < 45) Manifest.Minor = 45;
                if (mat.HasNormalScale && Manifest.Minor < 44) Manifest.Minor = 44;
                if (Manifest.Minor < 43 && mat.Textures.Any(t => t.MaterialScaleOffset.Count != 0)) Manifest.Minor = 43;
                if (mat.HasSmoothness && Manifest.Minor < 42) Manifest.Minor = 42;
                if (mat.HasEmissionMode && Manifest.Minor < 41) Manifest.Minor = 41;
                if (mat.EmissionColor.Count > 0 && Manifest.Minor < 40) Manifest.Minor = 40;
                if ((mat.Textures.Count != 0 || mat.HasOpacity) && Manifest.Minor < 12) Manifest.Minor = 12;
                if (mat.External != null && Manifest.Minor < 11) Manifest.Minor = 11;
            }
        }

        public SceneMesh AddMesh(string id, IEnumerable<Vector3> vertices, IEnumerable<int> triangles) =>
            AddMesh(id, vertices, triangles, null);

        public SceneMesh AddMesh(string id, IEnumerable<Vector3> vertices, IEnumerable<int> triangles,
            IEnumerable<Vector3>? normals, IEnumerable<Vector4>? tangents = null,
            IEnumerable<Vector4>? colors = null, IEnumerable<Vector2>? uv0 = null) =>
            AddMesh(id, vertices, triangles, normals, tangents, colors, uv0, null, null);

        public SceneMesh AddMesh(string id, IEnumerable<Vector3> vertices, IEnumerable<int> triangles,
            IEnumerable<Vector3>? normals, IEnumerable<Vector4>? tangents,
            IEnumerable<Vector4>? colors, IEnumerable<Vector2>? uv0, IEnumerable<int>? subMeshIndexCounts,
            IReadOnlyDictionary<int, IReadOnlyList<Vector2>>? additionalUVs) =>
            AddMesh(id, vertices, triangles, normals, tangents, colors, uv0, subMeshIndexCounts, additionalUVs, null);

        public SceneMesh AddMesh(string id, IEnumerable<Vector3> vertices, IEnumerable<int> triangles,
            IEnumerable<Vector3>? normals, IEnumerable<Vector4>? tangents,
            IEnumerable<Vector4>? colors, IEnumerable<Vector2>? uv0, IEnumerable<int>? subMeshIndexCounts,
            IReadOnlyDictionary<int, IReadOnlyList<Vector2>>? additionalUVs, IEnumerable<int>? quadSubMeshes) =>
            AddMesh(id, vertices, triangles, normals, tangents, colors, uv0, subMeshIndexCounts, additionalUVs,
                quadSubMeshes, true, false);

        public SceneMesh AddMesh(string id, IEnumerable<Vector3> vertices, IEnumerable<int> triangles,
            IEnumerable<Vector3>? normals, IEnumerable<Vector4>? tangents,
            IEnumerable<Vector4>? colors, IEnumerable<Vector2>? uv0, IEnumerable<int>? subMeshIndexCounts,
            IReadOnlyDictionary<int, IReadOnlyList<Vector2>>? additionalUVs, IEnumerable<int>? quadSubMeshes,
            bool isReadable, bool force32BitIndices, string? name = null)
        {
            var data = new Wire.Mesh { Id = id, DiscardCpuData = !isReadable, Force32BitIndices = force32BitIndices };
            if (name != null && name != id) data.Name = name;
            AddVectors(data.Vertices, vertices);
            data.Triangles.AddRange(triangles);
            if (normals != null) AddVectors(data.Normals, normals);
            if (tangents != null) AddVectors(data.Tangents, tangents);
            if (colors != null) AddVectors(data.Colors, colors);
            if (uv0 != null) AddVectors(data.Uv0, uv0);
            if (subMeshIndexCounts != null) data.SubMeshIndexCounts.AddRange(subMeshIndexCounts);
            if (quadSubMeshes != null) data.QuadSubMeshes.AddRange(quadSubMeshes);
            if (additionalUVs != null)
                foreach (var pair in additionalUVs)
                {
                    if (pair.Key < 1 || pair.Key > 7)
                        throw new InvalidDataException($"Invalid additional UV channel {pair.Key} in '{id}'.");
                    if (pair.Value.Count == 0) continue;
                    var channel = new Wire.Mesh.Types.UvChannel { Channel = (uint)pair.Key };
                    AddVectors(channel.Values, pair.Value);
                    data.AdditionalUvs.Add(channel);
                }
            var mesh = Register(meshes, id, new SceneMesh(data));
            Data.Meshes.Add(data);
            if (Manifest.Minor < mesh.RequiredMinor) Manifest.Minor = mesh.RequiredMinor;
            return mesh;
        }

        private static void AddVectors(RepeatedField<float> values, IEnumerable<Vector2> vectors)
        {
            foreach (var v in vectors)
            {
                values.Add(v.X);
                values.Add(v.Y);
            }
        }

        private static void AddVectors(RepeatedField<float> values, IEnumerable<Vector3> vectors)
        {
            foreach (var v in vectors)
            {
                values.Add(v.X);
                values.Add(v.Y);
                values.Add(v.Z);
            }
        }

        private static void AddVectors(RepeatedField<float> values, IEnumerable<Vector4> vectors)
        {
            foreach (var v in vectors)
            {
                values.Add(v.X);
                values.Add(v.Y);
                values.Add(v.Z);
                values.Add(v.W);
            }
        }

        public SceneMaterial AddMaterial(string id, Vector3 baseColor) =>
            AddMaterial(id, baseColor, Array.Empty<SceneTextureBinding>());

        public SceneMaterial AddMaterial(string id, Vector3 baseColor,
            IEnumerable<SceneTextureBinding> textures, float opacity = 1) =>
            AddMaterialCore(id, baseColor, textures, opacity, false);

        /// <summary>Accepts finite, non-negative RGB including values above one. Opacity remains normalized.</summary>
        public SceneMaterial AddHdrMaterial(string id, Vector3 baseColor,
            IEnumerable<SceneTextureBinding>? textures = null, float opacity = 1) =>
            AddMaterialCore(id, baseColor, textures ?? Array.Empty<SceneTextureBinding>(), opacity, true);

        public SceneMaterial AddHdrMaterial(string id, Vector3 baseColor, Vector4 emissionColor,
            IEnumerable<SceneTextureBinding>? textures = null, float opacity = 1) =>
            AddMaterialCore(id, baseColor, textures ?? Array.Empty<SceneTextureBinding>(), opacity, true, emissionColor);

        public SceneMaterial AddHdrMaterial(string id, Vector3 baseColor, Vector4 emissionColor,
            SceneEmissionMode mode, IEnumerable<SceneTextureBinding>? textures = null, float opacity = 1) =>
            AddMaterialCore(id, baseColor, textures ?? Array.Empty<SceneTextureBinding>(), opacity, true, emissionColor, mode);

        public SceneMaterial AddStandardMaterial(string id, Vector3 baseColor, float smoothness,
            IEnumerable<SceneTextureBinding>? textures = null, float opacity = 1,
            Vector4? emissionColor = null, SceneEmissionMode? emissionMode = null) =>
            AddMaterialCore(id, baseColor, textures ?? Array.Empty<SceneTextureBinding>(), opacity, true,
                emissionColor, emissionMode, smoothness);

        public SceneMaterial AddStandardMaterial(string id, Vector3 baseColor, float smoothness, float normalScale,
            IEnumerable<SceneTextureBinding> textures, float opacity = 1,
            Vector4? emissionColor = null, SceneEmissionMode? emissionMode = null) =>
            AddMaterialCore(id, baseColor, textures, opacity, true, emissionColor, emissionMode, smoothness, normalScale);

        public SceneMaterial AddStandardMaterial(string id, Vector3 baseColor, float smoothness, bool forceTransparent,
            IEnumerable<SceneTextureBinding>? textures = null, float opacity = 1, Vector4? emissionColor = null,
            SceneEmissionMode? emissionMode = null, float? normalScale = null) =>
            AddMaterialCore(id, baseColor, textures ?? Array.Empty<SceneTextureBinding>(), opacity, true,
                emissionColor, emissionMode, smoothness, normalScale, forceTransparent);

        private SceneMaterial AddMaterialCore(string id, Vector3 baseColor,
            IEnumerable<SceneTextureBinding> textures, float opacity, bool allowHdr, Vector4? emissionColor = null,
            SceneEmissionMode? mode = null, float? smoothness = null, float? normalScale = null, bool forceTransparent = false)
        {
            var data = new Wire.Material { Id = id, BaseColor = { baseColor.X, baseColor.Y, baseColor.Z } };
            if (opacity != 1) data.Opacity = opacity;
            else data.ForceTransparent = forceTransparent;
            if (normalScale.HasValue) data.NormalScale = normalScale.Value;
            if (smoothness.HasValue) data.Smoothness = smoothness.Value;
            if (mode.HasValue) data.EmissionMode = (uint)mode.Value;
            if (emissionColor is { } e) data.EmissionColor.Add(new[] { e.X, e.Y, e.Z, e.W });
            foreach (var binding in textures) data.Textures.Add(binding.ToWire());
            var mat = Register(materials, id, new SceneMaterial(data, allowHdr));
            if (data.ForceTransparent && Manifest.Minor < 45) Manifest.Minor = 45;
            if (normalScale.HasValue && Manifest.Minor < 44) Manifest.Minor = 44;
            if (Manifest.Minor < 43 && data.Textures.Any(t => t.MaterialScaleOffset.Count != 0)) Manifest.Minor = 43;
            if (smoothness.HasValue && Manifest.Minor < 42) Manifest.Minor = 42;
            if (mode.HasValue && Manifest.Minor < 41) Manifest.Minor = 41;
            if (emissionColor != null && Manifest.Minor < 40) Manifest.Minor = 40;
            if (Manifest.Minor < 39 && (baseColor.X > 1 || baseColor.Y > 1 || baseColor.Z > 1))
                Manifest.Minor = 39;
            if ((data.Textures.Count != 0 || data.HasOpacity) && Manifest.Minor < 12) Manifest.Minor = 12;
            Data.Materials.Add(data);
            if (Manifest.Minor < 1) Manifest.Minor = 1;
            return mat;
        }

        public SceneMaterial AddExternalMaterial(string id, string guid, long fileId, int type = 2)
        {
            var data = new Wire.Material
            {
                Id = id,
                External = new Wire.Material.Types.External { Guid = guid, FileId = fileId, Type = type }
            };
            var mat = Register(materials, id, new SceneMaterial(data));
            Data.Materials.Add(data);
            if (Manifest.Minor < 11) Manifest.Minor = 11;
            return mat;
        }

        private void ValidateResources()
        {
            foreach (var node in nodes)
            {
                if (node.HumanoidAvatarSource != null)
                {
                    if (node.GenericAvatar != null || node.GenericAvatarSource != null || node.HumanoidAvatar != null)
                        throw new InvalidDataException("Conflicting humanoid source and avatar settings.");
                    _ = node.CopiedHumanDescription;
                    if (Manifest.Minor < 25) Manifest.Minor = 25;
                }
                if (node.HumanoidAvatar is { } humanoid)
                {
                    if (node.GenericAvatar != null || node.GenericAvatarSource != null)
                        throw new InvalidDataException("Conflicting humanoid and generic avatars.");
                    if (Manifest.Minor < 24) Manifest.Minor = 24;
                    if (humanoid.HasModelSettings && Manifest.Minor < 72) Manifest.Minor = 72;
                }
                if (node.GenericAvatarSource != null)
                {
                    if (node.GenericAvatar != null)
                        throw new InvalidDataException("Cannot both create and copy a generic avatar.");
                    if (Manifest.Minor < 23) Manifest.Minor = 23;
                }
                if (node.GenericAvatar != null && Manifest.Minor < 22) Manifest.Minor = 22;
                if (node.RetainedMeshFilterId.Length != 0)
                {
                    if (node.Deformation is not { StaticMeshBounds: null } || !meshes.ContainsKey(node.RetainedMeshFilterId))
                        throw new InvalidDataException($"Expected a skinned renderer and a resolved MeshFilter on '{node.Id}'.");
                    if (Manifest.Minor < 68) Manifest.Minor = 68;
                }
                if (node.MeshCollider)
                {
                    if (node.MeshId.Length == 0 || node.Deformation?.Bones.Count > 0 && node.RetainedMeshFilterId.Length == 0)
                        throw new InvalidDataException($"MeshCollider requires an embedded mesh without bones on '{node.Id}'.");
                    uint version = node.Deformation == null ? 21u : 69u;
                    if (Manifest.Minor < version) Manifest.Minor = version;
                }
                if (node.Camera is { } camera)
                {
                    if (Manifest.Minor < 18) Manifest.Minor = 18;
                    if ((camera.OrthographicSize < 0 || camera.FocalLength <= 0) && Manifest.Minor < 47)
                        Manifest.Minor = 47;
                }
                if (node.Light != null && Manifest.Minor < 17) Manifest.Minor = 17;
                if (!node.RendererEnabled)
                {
                    if (node.MeshId.Length == 0)
                        throw new InvalidDataException($"Renderer state requires an embedded mesh on '{node.Id}'.");
                    if (Manifest.Minor < 15) Manifest.Minor = 15;
                }
                var slots = node.MaterialIds;
                if (node.MeshId.Length == 0 && slots.Count == 0) continue;
                if (!meshes.TryGetValue(node.MeshId, out var mesh))
                    throw new InvalidDataException($"Unresolved mesh '{node.MeshId}' on '{node.Id}'.");
                if (slots.Count != mesh.SubMeshIndexCounts.Count)
                    throw new InvalidDataException($"Expected one material per submesh on '{node.Id}'.");
                foreach (string id in slots)
                    if (!materials.ContainsKey(id))
                        throw new InvalidDataException($"Unresolved material '{id}' on '{node.Id}'.");
                if (slots.Count > 1 && Manifest.Minor < 8) Manifest.Minor = 8;
            }
        }
    }
}
