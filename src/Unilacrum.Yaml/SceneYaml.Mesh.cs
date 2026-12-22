using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;

namespace Unilacrum.Yaml
{
    public static partial class SceneYaml
    {
        private static readonly int[] MeshChannelDimensions = { 3, 3, 4, 4, 2 };

        private static string Hex(Action<BinaryWriter> write)
        {
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer);
            write(writer);
            return BitConverter.ToString(buffer.ToArray()).Replace("-", "").ToLowerInvariant();
        }

        private static void WriteMeshVector(BinaryWriter writer, Vector3 vector)
        {
            writer.Write(vector.X);
            writer.Write(vector.Y);
            writer.Write(vector.Z);
        }

        private static void WriteMeshVector(BinaryWriter writer, Vector4 vector)
        {
            writer.Write(vector.X);
            writer.Write(vector.Y);
            writer.Write(vector.Z);
            writer.Write(vector.W);
        }

        private static Vector3 ReadMeshVector3(BinaryReader reader) =>
            new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

        private static Vector4 ReadMeshVector4(BinaryReader reader) =>
            new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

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
            bool hasNormals = mesh.Normals.Count > 0;
            bool hasTangents = mesh.Tangents.Count > 0;
            bool hasColors = mesh.Colors.Count > 0;
            bool hasUv0 = mesh.UV0.Count > 0;
            string vertexData = Hex(writer =>
            {
                for (int i = 0; i < mesh.Vertices.Count; i++)
                {
                    WriteMeshVector(writer, mesh.Vertices[i]);
                    if (hasNormals) WriteMeshVector(writer, mesh.Normals[i]);
                    if (hasTangents) WriteMeshVector(writer, mesh.Tangents[i]);
                    if (hasColors) WriteMeshVector(writer, mesh.Colors[i]);
                    if (hasUv0)
                    {
                        writer.Write(mesh.UV0[i].X);
                        writer.Write(mesh.UV0[i].Y);
                    }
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
            var present = new[] { true, hasNormals, hasTangents, hasColors, hasUv0 };
            int offset = 0;
            for (int i = 0; i < 14; i++)
            {
                int dimension = i < present.Length && present[i] ? MeshChannelDimensions[i] : 0;
                text.Append($"    - stream: 0\n      offset: {(dimension == 0 ? 0 : offset)}\n      format: 0\n      dimension: {dimension}\n");
                offset += dimension * sizeof(float);
            }
            text.Append($"    m_DataSize: {vertexData.Length / 2}\n    _typelessdata: {vertexData}\n");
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

        private static (Vector3[], int[], Vector3[]?, Vector4[]?, Vector4[]?, Vector2[]?) ReadMesh(YamlMapping mesh)
        {
            var parts = Items(mesh, "m_SubMeshes");
            if (parts.Count != 1 || Int(mesh, "m_MeshCompression") != 0)
                throw new NotSupportedException("Expected one uncompressed submesh.");
            var part = Map(parts[0]);
            var data = Map(Field(mesh, "m_VertexData"));
            var channels = Items(data, "m_Channels");
            if (Int(part, "topology") != 0 || Int(part, "firstByte") != 0 || Int(part, "baseVertex") != 0)
                throw new NotSupportedException("Expected a triangle submesh with zero index and vertex offsets.");
            var present = new bool[MeshChannelDimensions.Length];
            int stride = 0;
            for (int i = 0; i < channels.Count; i++)
            {
                var channel = Map(channels[i]);
                int dimension = Int(channel, "dimension");
                if (dimension == 0) continue;
                if (i >= present.Length || dimension != MeshChannelDimensions[i] ||
                    Int(channel, "stream") != 0 || Int(channel, "offset") != stride || Int(channel, "format") != 0)
                    throw new NotSupportedException("Expected tightly interleaved float32 position, normal, tangent, color and UV0 channels.");
                present[i] = true;
                stride += dimension * sizeof(float);
            }
            if (!present[0]) throw new NotSupportedException("Expected a position channel.");
            int count = Int(data, "m_VertexCount");
            int size = Int(part, "indexCount");
            int format = Int(mesh, "m_IndexFormat");
            if (format is not (0 or 1) || Int(data, "m_DataSize") != (long)count * stride ||
                size <= 0 || size % 3 != 0 || count < 3)
                throw new InvalidDataException("Invalid vertex or index layout.");
            using var vertexBuffer = Buffer(Text(data, "_typelessdata"), stride, count);
            using var indexBuffer = Buffer(Text(mesh, "m_IndexBuffer"), format == 0 ? 2 : 4, size);
            var positions = new Vector3[count];
            var normals = present[1] ? new Vector3[count] : null;
            var tangents = present[2] ? new Vector4[count] : null;
            var colors = present[3] ? new Vector4[count] : null;
            var uv0 = present[4] ? new Vector2[count] : null;
            var indices = new int[size];
            for (int i = 0; i < count; i++)
            {
                positions[i] = ReadMeshVector3(vertexBuffer);
                if (normals != null) normals[i] = ReadMeshVector3(vertexBuffer);
                if (tangents != null) tangents[i] = ReadMeshVector4(vertexBuffer);
                if (colors != null) colors[i] = ReadMeshVector4(vertexBuffer);
                if (uv0 != null) uv0[i] = new Vector2(vertexBuffer.ReadSingle(), vertexBuffer.ReadSingle());
            }
            for (int i = 0; i < size; i++)
                indices[i] = format == 0 ? indexBuffer.ReadUInt16() : indexBuffer.ReadInt32();
            return (positions, indices, normals, tangents, colors, uv0);
        }
    }
}
