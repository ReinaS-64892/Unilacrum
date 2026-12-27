// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Numerics;
using Unilacrum.Yaml;

namespace Unilacrum.Prefabs;

// The CLI needs a non-overlapping lightmap atlas even without the Editor's unwrapper.
// Join coplanar neighbors, then pack the projected islands with one common texel scale.
internal static class SecondaryUV
{
    private sealed class Chart(Vector3 normal)
    {
        public readonly Vector3 Normal = normal;
        public readonly List<int> Vertices = new();
        public Vector2 Size;
        public Vector2 Origin;
    }

    internal static int[] Generate(YamlMapping settings, IReadOnlyList<Vector3> positions,
        List<int> indices, HashSet<int> quadStarts, out Vector2[] coordinates)
    {
        var faces = new List<(int Start, int End, Vector3 Normal)>();
        var neighbors = new Dictionary<(Vector3, Vector3), int>();
        var adjacent = new List<(int A, int B)>();
        for (int start = 0; start < indices.Count;)
        {
            bool quad = quadStarts.Contains(start);
            int end = start + (quad ? 6 : 3);
            Vector3 Point(int k) => positions[indices[start + (k == 3 ? 5 : k)]];
            var normal = Vector3.Cross(Point(1) - Point(0), Point(2) - Point(0));
            if (quad) normal += Vector3.Cross(Point(2) - Point(0), Point(3) - Point(0));
            normal = normal.LengthSquared() > 0 ? Vector3.Normalize(normal) : Vector3.Zero;
            int count = quad ? 4 : 3;
            for (int i = 0; i < count; i++)
            {
                var a = Point(i);
                var b = Point((i + 1) % count);
                if (neighbors.Remove((b, a), out int other))
                {
                    if (Vector3.Dot(normal, faces[other].Normal) >= .99999f)
                        adjacent.Add((other, faces.Count));
                }
                else neighbors.TryAdd((a, b), faces.Count);
            }
            faces.Add((start, end, normal));
            start = end;
        }

        var parents = Enumerable.Range(0, faces.Count).ToArray();
        int Find(int i)
        {
            while (parents[i] != i) i = parents[i] = parents[parents[i]];
            return i;
        }
        foreach (var (a, b) in adjacent)
        {
            int left = Find(a), right = Find(b);
            if (Vector3.Dot(faces[left].Normal, faces[right].Normal) >= .99999f)
                parents[right] = left;
        }

        var charts = new Dictionary<int, Chart>();
        var vertices = new Dictionary<(int Chart, int Vertex), int>();
        var source = new List<int>();
        for (int i = 0; i < faces.Count; i++)
        {
            int id = Find(i);
            if (!charts.TryGetValue(id, out var chart))
                charts.Add(id, chart = new Chart(faces[id].Normal));
            for (int k = faces[i].Start; k < faces[i].End; k++)
            {
                int vertex = indices[k];
                if (!vertices.TryGetValue((id, vertex), out int index))
                {
                    index = source.Count;
                    source.Add(vertex);
                    vertices.Add((id, vertex), index);
                    chart.Vertices.Add(index);
                }
                indices[k] = index;
            }
        }
        coordinates = new Vector2[source.Count];
        foreach (var chart in charts.Values)
        {
            var normal = chart.Normal == Vector3.Zero ? Vector3.UnitY : chart.Normal;
            var u = Vector3.Normalize(Vector3.Cross(Math.Abs(normal.Y) < .9f ? Vector3.UnitY : Vector3.UnitX, normal));
            var v = Vector3.Cross(normal, u);
            var low = new Vector2(float.MaxValue);
            var high = new Vector2(float.MinValue);
            foreach (int i in chart.Vertices)
            {
                var p = positions[source[i]];
                var uv = new Vector2(Vector3.Dot(p, u), Vector3.Dot(p, v));
                coordinates[i] = uv;
                low = Vector2.Min(low, uv);
                high = Vector2.Max(high, uv);
            }
            chart.Size = high - low;
            foreach (int i in chart.Vertices) coordinates[i] -= low;
        }

        float Setting(string name, float fallback) =>
            float.TryParse(FbxModel.GetSetting(settings, name), NumberStyles.Float, CultureInfo.InvariantCulture,
                out float value) && float.IsFinite(value) && value > 0 ? value : fallback;
        float margin = FbxModel.GetSetting(settings, "secondaryUVMarginMethod") == "0"
            ? Setting("secondaryUVPackMargin", 4) / 1024
            : 1 / (Setting("secondaryUVMinLightmapResolution", 40) * Setting("secondaryUVMinObjectScale", 1));
        var ordered = charts.Values.OrderByDescending(c => c.Size.Y).ThenByDescending(c => c.Size.X).ToArray();
        if (ordered.Length == 0) return [];
        margin = Math.Min(margin, .25f / MathF.Ceiling(MathF.Sqrt(ordered.Length)));
        bool Pack(float scale)
        {
            float x = 0, y = 0, row = 0;
            foreach (var chart in ordered)
            {
                var size = chart.Size * scale + new Vector2(margin);
                if (x + size.X > 1)
                {
                    x = 0;
                    y += row;
                    row = 0;
                }
                if (size.X > 1 || y + size.Y > 1) return false;
                chart.Origin = new Vector2(x, y) + new Vector2(margin * .5f);
                row = Math.Max(row, size.Y);
                x += size.X;
            }
            return true;
        }
        float min = 0, max = 1 / Math.Max(1e-20f, ordered.Max(c => Math.Max(c.Size.X, c.Size.Y)));
        for (int i = 0; i < 24; i++)
        {
            float mid = (min + max) * .5f;
            if (Pack(mid)) min = mid; else max = mid;
        }
        Pack(min);
        foreach (var chart in ordered)
            foreach (int i in chart.Vertices) coordinates[i] = chart.Origin + coordinates[i] * min;
        return source.ToArray();
    }
}
