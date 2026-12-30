// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using Kind = Unilacrum.Yaml.Wire.Node.KindOneofCase;

namespace Unilacrum.Prefabs;

/// <summary>Cloth uses one particle per position, in first vertex occurrence order.</summary>
public static class FbxClothVertexOrder
{
    // Reproduce the ModelImporter face traversal without reordering the actual
    // mesh, its skin weights, blend shapes or indices used by other components.
    internal static IEnumerable<int> Traverse(IReadOnlyList<int> indices, int start, int count)
    {
        var adjacent = new Dictionary<int, List<int>>();
        for (int i = start; i < start + count; i++)
        {
            int v = indices[i];
            if (!adjacent.TryGetValue(v, out var faces)) adjacent.Add(v, faces = new());
            faces.Add(start + (i - start) / 3 * 3);
        }

        var cache = new List<int>(16);
        var used = new bool[count / 3];
        int Degree(int i) => adjacent[indices[i]].Count;
        // Seed islands at boundary faces. Faces enter each queue in the
        // order in which their vertices reach a single remaining triangle.
        var tips = new Queue<int>();
        var edges = new Queue<int>();
        void Enqueue(int f)
        {
            int ends = 0;
            for (int j = f; j < f + 3; j++) if (Degree(j) == 1) ends++;
            if (ends == 1) edges.Enqueue(f);
            if (ends == 2 || ends == 3) tips.Enqueue(f);
        }
        for (int f = start; f < start + count; f += 3) Enqueue(f);
        int Seed()
        {
            while (tips.TryDequeue(out int tip))
                if (!used[(tip - start) / 3]) return tip;
            while (edges.TryDequeue(out int edge))
                if (!used[(edge - start) / 3]) return edge;
            int vertex = -1, degree = int.MaxValue;
            foreach (var (v, faces) in adjacent)
                if (faces.Count > 0 && (faces.Count < degree || (faces.Count == degree && v > vertex)))
                    (vertex, degree) = (v, faces.Count);
            return adjacent[vertex][0];
        }
        // The observed order prioritizes cache hits, then vertices with
        // few faces left. A full group of eight ranks ahead of a single face.
        int Rank(int i)
        {
            int bonus = (Degree(i) % 8) switch { 0 => 64, 1 => 16, 2 => 4, 3 => 1, _ => 0 };
            return (cache.Contains(indices[i]) ? 256 : 0) + bonus;
        }

        // In a disconnected mesh a new island starts at a low-valence face.
        // Cache ties follow the oldest vertex, then the original polygon order.
        for (int left = count / 3; left > 0; left--)
        {
            int best = -1, score = int.MinValue;
            foreach (int v in cache)
                foreach (int f in adjacent[v])
                {
                    int priority = Rank(f) + Rank(f + 1) + Rank(f + 2);
                    if (priority > score) (score, best) = (priority, f);
                }
            if (best < 0) best = Seed();
            used[(best - start) / 3] = true;
            for (int j = best; j < best + 3; j++)
            {
                int v = indices[j];
                adjacent[v].Remove(best);
                if (adjacent[v].Count == 1) Enqueue(adjacent[v][0]);
                cache.Remove(v);
                cache.Add(v);
                yield return v;
            }
            if (cache.Count > 16) cache.RemoveRange(0, cache.Count - 16);
        }
    }

    /// <summary>Rebind the expanded prefab's Cloth once when resolving its FBX
    /// mesh. The component and mesh are then in the same SceneDocument order.</summary>
    public static void Bind(string file, SceneMesh mesh, SceneComponent cloth)
    {
        if (cloth.ClassId != 183) throw new ArgumentException("Expected Cloth.", nameof(cloth));
        if (FromModel(file, mesh) is { } map) Apply(cloth, map);
    }

    internal static void Apply(SceneComponent cloth, int[] map)
    {
        var coefficients = cloth.Properties.FieldOrDefault("m_Coefficients")?.Items.ToArray();
        if (coefficients is { Length: > 0 } && coefficients.Length != map.Length)
            throw new InvalidDataException($"Cloth has {coefficients.Length} coefficients for {map.Length} particles.");

        ComponentValue? Indices(string name, bool virtualParticles)
        {
            var data = cloth.Properties.FieldOrDefault(name);
            if (data == null) return null;
            var bytes = data.Kind == Kind.Scalar ? Convert.FromHexString(data.Scalar) : null;
            if (bytes != null && bytes.Length % 4 != 0)
                throw new InvalidDataException($"Invalid Cloth.{name} packed indices.");
            var indices = bytes == null
                ? data.Items.Select(x => uint.Parse(x.Scalar, CultureInfo.InvariantCulture)).ToArray()
                : Enumerable.Range(0, bytes.Length / 4).Select(i => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i * 4))).ToArray();
            if (virtualParticles && indices.Length % 4 != 0)
                throw new InvalidDataException("Invalid Cloth virtual particle tuples.");
            for (int i = 0; i < indices.Length; i++)
            {
                // Three particle indices followed by an index into the weights array.
                if (virtualParticles && i % 4 == 3) continue;
                if (indices[i] >= map.Length) throw new InvalidDataException($"Out of range Cloth.{name} index.");
                indices[i] = (uint)map[indices[i]];
                if (bytes != null) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), indices[i]);
            }
            return bytes != null ? ComponentValue.Text(Convert.ToHexString(bytes)) :
                ComponentValue.Sequence(indices.Select(i => ComponentValue.Text(i.ToString(CultureInfo.InvariantCulture))).ToArray());
        }

        var collisions = Indices("m_SelfAndInterCollisionIndices", false);
        var particles = Indices("m_VirtualParticleIndices", true);
        if (coefficients is { Length: > 0 })
        {
            var reordered = new ComponentValue[map.Length];
            for (int i = 0; i < map.Length; i++) reordered[map[i]] = coefficients[i];
            cloth.SetField("m_Coefficients", ComponentValue.Sequence(reordered));
        }
        if (collisions != null) cloth.SetField("m_SelfAndInterCollisionIndices", collisions);
        if (particles != null) cloth.SetField("m_VirtualParticleIndices", particles);
    }

    /// <summary>Maps Unity Cloth indices to the current mesh's welded positions.
    /// Returns null when the model does not use both optimization passes.</summary>
    internal static int[]? FromModel(string file, SceneMesh mesh)
    {
        if (mesh.QuadSubMeshes.Count != 0 || mesh.Vertices.Count == 0) return null;
        var settings = FbxModel.ImportSettings(file, readModelExtras: true, geometryOnly: true).Meshes;
        string? flags = FbxModel.GetSetting(settings, "meshOptimizationFlags");
        if (flags == null ? FbxModel.GetSetting(settings, "optimizeMesh") == "0" :
            (int.Parse(flags, CultureInfo.InvariantCulture) & 3) != 3) return null;
        return Map(mesh);
    }

    internal static int[] Map(SceneMesh mesh)
    {
        var particles = new Dictionary<Vector3, int>();
        foreach (var p in mesh.Vertices) particles.TryAdd(p, particles.Count);
        var result = new List<int>();
        var seen = new HashSet<int>();
        int start = 0;
        foreach (int count in mesh.SubMeshIndexCounts)
        {
            foreach (int vertex in Traverse(mesh.Triangles, start, count))
            {
                int particle = particles[mesh.Vertices[vertex]];
                if (seen.Add(particle)) result.Add(particle);
            }
            start += count;
        }
        if (result.Count != particles.Count) throw new InvalidDataException("Unreferenced Cloth vertices.");
        return result.ToArray();
    }
}
