using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Numerics;

namespace Unilacrum
{
    public sealed class SceneMesh
    {
        public string Id { get; }
        public IReadOnlyList<Vector3> Vertices { get; }
        public IReadOnlyList<int> Triangles { get; }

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
            Vertices = System.Array.AsReadOnly(vertices);
            Triangles = new ReadOnlyCollection<int>(data.Triangles);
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
            foreach (var mesh in Data.Meshes) Register(meshes, mesh.Id, new SceneMesh(mesh));
            foreach (var mat in Data.Materials) Register(materials, mat.Id, new SceneMaterial(mat));
        }

        public SceneMesh AddMesh(string id, IEnumerable<Vector3> vertices, IEnumerable<int> triangles)
        {
            var data = new Wire.Mesh { Id = id };
            foreach (var v in vertices)
            {
                data.Vertices.Add(v.X);
                data.Vertices.Add(v.Y);
                data.Vertices.Add(v.Z);
            }
            data.Triangles.AddRange(triangles);
            var mesh = Register(meshes, id, new SceneMesh(data));
            Data.Meshes.Add(data);
            if (Manifest.Minor < 1) Manifest.Minor = 1;
            return mesh;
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
