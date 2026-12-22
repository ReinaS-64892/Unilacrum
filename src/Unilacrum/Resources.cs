using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Numerics;
using Google.Protobuf.Collections;

namespace Unilacrum
{
    public sealed class SceneMesh
    {
        public string Id { get; }
        public IReadOnlyList<Vector3> Vertices { get; }
        public IReadOnlyList<int> Triangles { get; }
        public IReadOnlyList<Vector3> Normals { get; }
        public IReadOnlyList<Vector4> Tangents { get; }
        public IReadOnlyList<Vector4> Colors { get; }
        public IReadOnlyList<Vector2> UV0 { get; }

        internal bool HasVertexAttributes =>
            Normals.Count != 0 || Tangents.Count != 0 || Colors.Count != 0 || UV0.Count != 0;

        internal SceneMesh(Wire.Mesh data)
        {
            Id = data.Id;
            var xyz = data.Vertices;
            if (xyz.Count < 9 || xyz.Count % 3 != 0 ||
                data.Triangles.Count == 0 || data.Triangles.Count % 3 != 0)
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
            Normals = ReadChannel(data.Normals, 3, "normals", (values, i) =>
                new Vector3(values[i], values[i + 1], values[i + 2]));
            Tangents = ReadChannel(data.Tangents, 4, "tangents", (values, i) =>
                new Vector4(values[i], values[i + 1], values[i + 2], values[i + 3]));
            Colors = ReadChannel(data.Colors, 4, "colors", (values, i) =>
                new Vector4(values[i], values[i + 1], values[i + 2], values[i + 3]));
            UV0 = ReadChannel(data.Uv0, 2, "UV0", (values, i) => new Vector2(values[i], values[i + 1]));
        }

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

    public sealed class SceneMaterial
    {
        public string Id { get; }
        public Vector3 BaseColor { get; }

        internal SceneMaterial(Wire.Material data)
        {
            Id = data.Id;
            var rgb = data.BaseColor;
            if (rgb.Count != 3) throw new InvalidDataException($"Expected RGB on '{Id}'.");
            foreach (float channel in rgb)
                if (!(channel >= 0 && channel <= 1))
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
            foreach (var mesh in Data.Meshes)
            {
                var resource = Register(meshes, mesh.Id, new SceneMesh(mesh));
                if (resource.HasVertexAttributes && Manifest.Minor < 7) Manifest.Minor = 7;
            }
            foreach (var mat in Data.Materials) Register(materials, mat.Id, new SceneMaterial(mat));
        }

        public SceneMesh AddMesh(string id, IEnumerable<Vector3> vertices, IEnumerable<int> triangles) =>
            AddMesh(id, vertices, triangles, null);

        public SceneMesh AddMesh(string id, IEnumerable<Vector3> vertices, IEnumerable<int> triangles,
            IEnumerable<Vector3>? normals, IEnumerable<Vector4>? tangents = null,
            IEnumerable<Vector4>? colors = null, IEnumerable<Vector2>? uv0 = null)
        {
            var data = new Wire.Mesh { Id = id };
            AddVectors(data.Vertices, vertices);
            data.Triangles.AddRange(triangles);
            if (normals != null) AddVectors(data.Normals, normals);
            if (tangents != null) AddVectors(data.Tangents, tangents);
            if (colors != null) AddVectors(data.Colors, colors);
            if (uv0 != null)
                foreach (var uv in uv0)
                {
                    data.Uv0.Add(uv.X);
                    data.Uv0.Add(uv.Y);
                }
            var mesh = Register(meshes, id, new SceneMesh(data));
            Data.Meshes.Add(data);
            uint minor = mesh.HasVertexAttributes ? 7u : 1u;
            if (Manifest.Minor < minor) Manifest.Minor = minor;
            return mesh;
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

        public SceneMaterial AddMaterial(string id, Vector3 baseColor)
        {
            var data = new Wire.Material { Id = id, BaseColor = { baseColor.X, baseColor.Y, baseColor.Z } };
            var mat = Register(materials, id, new SceneMaterial(data));
            Data.Materials.Add(data);
            if (Manifest.Minor < 1) Manifest.Minor = 1;
            return mat;
        }

        private void ValidateResources()
        {
            foreach (var node in nodes)
            {
                if (node.MeshId.Length == 0 && node.MaterialId.Length == 0) continue;
                if (!meshes.ContainsKey(node.MeshId) || !materials.ContainsKey(node.MaterialId))
                    throw new InvalidDataException($"Unresolved mesh/material on '{node.Id}': '{node.MeshId}', '{node.MaterialId}'.");
            }
        }
    }
}
