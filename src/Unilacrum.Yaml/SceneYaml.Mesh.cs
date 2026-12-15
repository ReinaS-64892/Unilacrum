using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;

namespace Unilacrum.Yaml
{
    public static partial class SceneYaml
    {
        private static string Hex(Action<BinaryWriter> write)
        {
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer);
            write(writer);
            return BitConverter.ToString(buffer.ToArray()).Replace("-", "").ToLowerInvariant();
        }

        private static UnityAsset WriteMesh(SceneMesh mesh)
        {
            var min = mesh.Vertices.Aggregate(Vector3.Min);
            var max = mesh.Vertices.Aggregate(Vector3.Max);
            var center = min / 2 + max / 2;
            var extent = max / 2 - min / 2;
            bool wide = mesh.Vertices.Count > 65535;
            string indices = Hex(writer =>
            {
                foreach (int i in mesh.Triangles)
                    if (wide) writer.Write(i); else writer.Write((ushort)i);
            });
            string positions = Hex(writer =>
            {
                foreach (var v in mesh.Vertices)
                {
                    writer.Write(v.X);
                    writer.Write(v.Y);
                    writer.Write(v.Z);
                }
            });
            var text = new StringBuilder();
            text.Append("  serializedVersion: 11\n  m_SubMeshes:\n  - serializedVersion: 2\n");
            text.Append($"    firstByte: 0\n    indexCount: {mesh.Triangles.Count}\n    topology: 0\n");
            text.Append($"    baseVertex: 0\n    firstVertex: 0\n    vertexCount: {mesh.Vertices.Count}\n");
            text.Append($"    localAABB:\n      m_Center: {Vec(center)}\n      m_Extent: {Vec(extent)}\n");
            text.Append("  m_MeshCompression: 0\n  m_IsReadable: 1\n  m_KeepVertices: 1\n  m_KeepIndices: 1\n");
            text.Append($"  m_IndexFormat: {(wide ? 1 : 0)}\n  m_IndexBuffer: {indices}\n");
            text.Append($"  m_VertexData:\n    serializedVersion: 3\n    m_VertexCount: {mesh.Vertices.Count}\n    m_Channels:\n");
            for (int i = 0; i < 14; i++)
                text.Append($"    - stream: 0\n      offset: 0\n      format: 0\n      dimension: {(i == 0 ? 3 : 0)}\n");
            text.Append($"    m_DataSize: {positions.Length / 2}\n    _typelessdata: {positions}\n");
            text.Append($"  m_LocalAABB:\n    m_Center: {Vec(center)}\n    m_Extent: {Vec(extent)}\n");
            return Resource(".asset", 4300000, "--- !u!43 &4300000\nMesh:\n", text.ToString());
        }

        private static BinaryReader Buffer(string hex, int width, int count)
        {
            if (count < 0 || hex.Length != (long)width * count * 2)
                throw new InvalidDataException("Invalid mesh buffer length.");
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
                if (!byte.TryParse(hex.AsSpan(i * 2, 2), System.Globalization.NumberStyles.AllowHexSpecifier,
                    Invariant, out bytes[i])) throw new InvalidDataException("Invalid mesh hex data.");
            return new BinaryReader(new MemoryStream(bytes, false));
        }

        private static (Vector3[], int[]) ReadMesh(YamlMapping mesh)
        {
            var parts = Items(mesh, "m_SubMeshes");
            if (parts.Count != 1 || Int(mesh, "m_MeshCompression") != 0)
                throw new NotSupportedException("Expected one uncompressed submesh.");
            var part = Map(parts[0]);
            var data = Map(Field(mesh, "m_VertexData"));
            var channels = Items(data, "m_Channels");
            if (channels.Count == 0 || Int(Map(channels[0]), "dimension") != 3 ||
                Int(Map(channels[0]), "stream") != 0 || Int(Map(channels[0]), "offset") != 0 ||
                Int(Map(channels[0]), "format") != 0 ||
                channels.Skip(1).Any(c => Int(Map(c), "dimension") != 0) ||
                Int(part, "topology") != 0 || Int(part, "firstByte") != 0 || Int(part, "baseVertex") != 0)
                throw new NotSupportedException("Expected triangles and a position-only float32 stream.");
            int count = Int(data, "m_VertexCount");
            int size = Int(part, "indexCount");
            int format = Int(mesh, "m_IndexFormat");
            if (format is not (0 or 1) || Int(data, "m_DataSize") != count * 12L ||
                size <= 0 || size % 3 != 0 || count < 3)
                throw new InvalidDataException("Invalid vertex or index layout.");
            using var vertexBuffer = Buffer(Text(data, "_typelessdata"), 12, count);
            using var indexBuffer = Buffer(Text(mesh, "m_IndexBuffer"), format == 0 ? 2 : 4, size);
            var positions = new Vector3[count];
            var indices = new int[size];
            for (int i = 0; i < count; i++)
                positions[i] = new Vector3(vertexBuffer.ReadSingle(), vertexBuffer.ReadSingle(), vertexBuffer.ReadSingle());
            for (int i = 0; i < size; i++)
                indices[i] = format == 0 ? indexBuffer.ReadUInt16() : indexBuffer.ReadInt32();
            return (positions, indices);
        }
    }
}
