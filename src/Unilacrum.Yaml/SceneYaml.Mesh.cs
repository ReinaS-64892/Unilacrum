// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;

namespace Unilacrum.Yaml
{
    public static partial class SceneYaml
    {
        private const int FirstMeshUvChannel = 4;
        private const int MeshUvChannelCount = 8;
        private static readonly int[] MeshChannelDimensions = { 3, 3, 4, 4, 2, 2, 2, 2, 2, 2, 2, 2 };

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
            var min = mesh.Vertices.DefaultIfEmpty().Aggregate(Vector3.Min);
            var max = mesh.Vertices.DefaultIfEmpty().Aggregate(Vector3.Max);
            bool wide = mesh.Uses32BitIndices;
            int indexWidth = wide ? sizeof(uint) : sizeof(ushort);
            string indices = Hex(writer =>
            {
                foreach (int i in mesh.Triangles)
                    if (wide) writer.Write(i); else writer.Write((ushort)i);
            });
            bool hasNormals = mesh.Normals.Count > 0;
            bool hasTangents = mesh.Tangents.Count > 0;
            bool hasColors = mesh.Colors.Count > 0;
            var uvs = Enumerable.Range(0, MeshUvChannelCount).Select(mesh.GetUVs).ToArray();
            var presentUvs = uvs.Where(uv => uv.Count > 0).ToArray();
            string vertexData = Hex(writer =>
            {
                for (int i = 0; i < mesh.Vertices.Count; i++)
                {
                    WriteMeshVector(writer, mesh.Vertices[i]);
                    if (hasNormals) WriteMeshVector(writer, mesh.Normals[i]);
                    if (hasTangents) WriteMeshVector(writer, mesh.Tangents[i]);
                    if (hasColors) WriteMeshVector(writer, mesh.Colors[i]);
                    foreach (var uv in presentUvs)
                    {
                        writer.Write(uv[i].X);
                        writer.Write(uv[i].Y);
                    }
                }
            });
            var text = new StringBuilder();
            text.Append("  serializedVersion: 11\n  m_SubMeshes:\n");
            int firstIndex = 0;
            foreach (int indexCount in mesh.SubMeshIndexCounts)
            {
                int firstVertex = 0, lastVertex = -1;
                var subMin = Vector3.Zero;
                var subMax = Vector3.Zero;
                int end = firstIndex + indexCount;
                if (indexCount > 0)
                {
                    int index = mesh.Triangles[firstIndex];
                    firstVertex = lastVertex = index;
                    subMin = subMax = mesh.Vertices[index];
                    for (int i = firstIndex + 1; i < end; i++)
                    {
                        index = mesh.Triangles[i];
                        firstVertex = Math.Min(firstVertex, index);
                        lastVertex = Math.Max(lastVertex, index);
                        subMin = Vector3.Min(subMin, mesh.Vertices[index]);
                        subMax = Vector3.Max(subMax, mesh.Vertices[index]);
                    }
                }
                text.Append($"  - serializedVersion: 2\n    firstByte: {(long)firstIndex * indexWidth}\n");
                text.Append($"    indexCount: {indexCount}\n    topology: 0\n    baseVertex: 0\n");
                text.Append($"    firstVertex: {firstVertex}\n    vertexCount: {lastVertex - firstVertex + 1}\n");
                AppendBounds(text, "    ", "localAABB", subMin, subMax);
                firstIndex = end;
            }
            text.Append($"  m_MeshCompression: 0\n  m_IsReadable: {(mesh.IsReadable ? 1 : 0)}\n  m_KeepVertices: 1\n  m_KeepIndices: 1\n");
            text.Append($"  m_IndexFormat: {(wide ? 1 : 0)}\n  m_IndexBuffer: {indices}\n");
            text.Append($"  m_VertexData:\n    serializedVersion: 3\n    m_VertexCount: {mesh.Vertices.Count}\n    m_Channels:\n");
            var present = new[] { true, hasNormals, hasTangents, hasColors }
                .Concat(uvs.Select(uv => uv.Count > 0)).ToArray();
            int offset = 0;
            for (int i = 0; i < 14; i++)
            {
                int dimension = i < present.Length && present[i] ? MeshChannelDimensions[i] : 0;
                text.Append($"    - stream: 0\n      offset: {(dimension == 0 ? 0 : offset)}\n      format: 0\n      dimension: {dimension}\n");
                offset += dimension * sizeof(float);
            }
            text.Append($"    m_DataSize: {vertexData.Length / 2}\n    _typelessdata: {vertexData}\n");
            AppendBounds(text, "  ", "m_LocalAABB", min, max);
            return Resource(".asset", 4300000, "--- !u!43 &4300000\nMesh:\n", text.ToString(), mesh.Name);
        }

        private static void AppendBounds(StringBuilder text, string indent, string field, Vector3 min, Vector3 max)
        {
            var center = min / 2 + max / 2;
            var extent = max / 2 - min / 2;
            text.Append($"{indent}{field}:\n{indent}  m_Center: {Vec(center)}\n{indent}  m_Extent: {Vec(extent)}\n");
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

        private static (Vector3[], int[], Vector3[]?, Vector4[]?, Vector4[]?, IReadOnlyList<Vector2>?, int[],
            IReadOnlyDictionary<int, IReadOnlyList<Vector2>>) ReadMesh(YamlMapping mesh)
        {
            var parts = Items(mesh, "m_SubMeshes");
            if (parts.Count == 0 || Int(mesh, "m_MeshCompression") != 0)
                throw new NotSupportedException("Expected uncompressed submeshes.");
            int format = Int(mesh, "m_IndexFormat");
            if (format is not (0 or 1)) throw new InvalidDataException("Invalid index format.");
            int indexWidth = format == 0 ? sizeof(ushort) : sizeof(uint);
            var subMeshIndexCounts = new int[parts.Count];
            int size = 0;
            for (int i = 0; i < parts.Count; i++)
            {
                var part = Map(parts[i]);
                if (Int(part, "topology") != 0 || Int(part, "baseVertex") != 0 ||
                    Int(part, "firstByte") != (long)size * indexWidth)
                    throw new NotSupportedException("Expected contiguous triangle submeshes with zero base vertices.");
                int indexCount = Int(part, "indexCount");
                if (indexCount < 0 || indexCount % 3 != 0 || indexCount > int.MaxValue - size)
                    throw new InvalidDataException("Invalid submesh index count.");
                subMeshIndexCounts[i] = indexCount;
                size += indexCount;
            }
            var data = Map(Field(mesh, "m_VertexData"));
            var channels = Items(data, "m_Channels");
            var present = new bool[MeshChannelDimensions.Length];
            int stride = 0;
            for (int i = 0; i < channels.Count; i++)
            {
                var channel = Map(channels[i]);
                int dimension = Int(channel, "dimension");
                if (dimension == 0) continue;
                if (i >= present.Length || dimension != MeshChannelDimensions[i] ||
                    Int(channel, "stream") != 0 || Int(channel, "offset") != stride || Int(channel, "format") != 0)
                    throw new NotSupportedException("Expected tightly interleaved float32 position, normal, tangent, color and 2D UV channels.");
                present[i] = true;
                stride += dimension * sizeof(float);
            }
            if (!present[0]) throw new NotSupportedException("Expected a position channel.");
            int count = Int(data, "m_VertexCount");
            if (Int(data, "m_DataSize") != (long)count * stride || (size == 0 ? count != 0 : count < 3))
                throw new InvalidDataException("Invalid vertex layout.");
            using var vertexBuffer = Buffer(Text(data, "_typelessdata"), stride, count);
            using var indexBuffer = Buffer(Text(mesh, "m_IndexBuffer"), indexWidth, size);
            var positions = new Vector3[count];
            var normals = present[1] ? new Vector3[count] : null;
            var tangents = present[2] ? new Vector4[count] : null;
            var colors = present[3] ? new Vector4[count] : null;
            var uvs = new List<Vector2[]>();
            var additionalUvs = new Dictionary<int, IReadOnlyList<Vector2>>();
            Vector2[]? uv0 = null;
            for (int channel = 0; channel < MeshUvChannelCount; channel++)
            {
                if (!present[FirstMeshUvChannel + channel]) continue;
                var values = new Vector2[count];
                uvs.Add(values);
                if (channel == 0) uv0 = values;
                else additionalUvs.Add(channel, values);
            }
            var indices = new int[size];
            for (int i = 0; i < count; i++)
            {
                positions[i] = ReadMeshVector3(vertexBuffer);
                if (normals != null) normals[i] = ReadMeshVector3(vertexBuffer);
                if (tangents != null) tangents[i] = ReadMeshVector4(vertexBuffer);
                if (colors != null) colors[i] = ReadMeshVector4(vertexBuffer);
                foreach (var uv in uvs)
                    uv[i] = new Vector2(vertexBuffer.ReadSingle(), vertexBuffer.ReadSingle());
            }
            for (int i = 0; i < size; i++)
                indices[i] = format == 0 ? indexBuffer.ReadUInt16() : indexBuffer.ReadInt32();
            return (positions, indices, normals, tangents, colors, uv0, subMeshIndexCounts, additionalUvs);
        }
    }
}
