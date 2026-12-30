// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;

namespace Unilacrum.Prefabs;

internal static class LegacyClipBounds
{
    // Clip bounds use the Animation owner. Renderer bounds accumulate across
    // clips in the moving root bone's space, starting with the rest shape.
    internal sealed class SkinBounds
    {
        private readonly Dictionary<SceneNode, (Vector3 Low, Vector3 High)> boxes = new();

        public void Include(SceneNode node, ReadOnlySpan<Vector3> positions, Matrix4x4 inverse)
        {
            if (!boxes.TryGetValue(node, out var box))
            {
                var rest = node.Deformation!.Renderer!.LocalBounds;
                box = (rest.Center - rest.Extents, rest.Center + rest.Extents);
            }
            foreach (var position in positions)
            {
                var p = Vector3.Transform(position, inverse);
                box.Low = Vector3.Min(box.Low, p);
                box.High = Vector3.Max(box.High, p);
            }
            boxes[node] = box;
        }

        public void Apply()
        {
            foreach (var (node, box) in boxes)
            {
                var skin = node.Deformation!;
                var settings = skin.Renderer!;
                var bounds = new SceneBounds((box.Low + box.High) * .5f, (box.High - box.Low) * .5f);
                node.SetDeformation(skin.Bones, skin.Influences, skin.Frames, skin.RootBoneId,
                    new SceneSkinnedRenderer(settings.MeshBounds, bounds, settings.UpdateWhenOffscreen,
                        settings.SkinnedMotionVectors, settings.Quality));
            }
        }
    }

    // Nodes from the FBX reader are in parent-first order.
    internal static SceneBounds Calculate(SceneDocument scene, SceneAnimation clip, string owner, SkinBounds renderers)
    {
        if (clip.Transforms.Count == 0) return default;
        var nodes = scene.Nodes.ToArray();
        var ids = nodes.Select((n, i) => (n.Id, i)).ToDictionary(p => p.Id, p => p.i);
        var tracks = clip.Transforms.ToDictionary(t => t.NodeId);
        var parents = new int[nodes.Length];
        var moving = new bool[nodes.Length];
        var world = new Matrix4x4[nodes.Length];
        var channels = new TransformTrack?[nodes.Length];
        var root = ids[owner];
        for (int i = 0; i < nodes.Length; i++)
        {
            int parent = parents[i] = nodes[i].ParentId is string id ? ids[id] : -1;
            channels[i] = tracks.GetValueOrDefault(nodes[i].Id);
            moving[i] = channels[i] != null || parent >= 0 && moving[parent];
        }

        var meshes = scene.Meshes;
        var targets = new List<(int Node, SceneMesh Mesh, int[] Bones)>();
        long cost = nodes.Length;
        for (int i = 0; i < nodes.Length; i++)
        {
            var n = nodes[i];
            if (string.IsNullOrEmpty(n.MeshId)) continue;
            var skin = n.Deformation;
            var bones = skin is { Influences.Count: > 0 } ? skin.Bones.Select(b => b.NodeId.Length == 0 ? -1 : ids[b.NodeId]).ToArray() : [];
            if (bones.Length == 0 ? !moving[i] : !bones.Any(b => b >= 0 && moving[b])) continue;
            var mesh = meshes[n.MeshId];
            targets.Add((i, mesh, bones));
            cost += mesh.Vertices.Count + bones.Length + (skin?.Influences.Count ?? 0);
        }
        if (targets.Count == 0) return default;

        // Float frame stepping can leave the end key just outside the sampled range.
        float step = 1f / (float)clip.FrameRate;
        float start = (float)(clip.StartTime * clip.FrameRate) * step;
        float end = (float)((clip.StartTime + clip.Duration) * clip.FrameRate) * step;
        float time = 0;
        int last = 0;
        while (last + 1 < clip.SampleCount && time + step <= end - start) { time += step; last++; }
        // Bound the cost of sampling large meshes while retaining both ends.
        int stride = (int)Math.Max(1, Math.Ceiling(last / (double)Math.Max(1, 32000000 / cost)));
        var positions = new Vector3[targets.Max(t => t.Mesh.Vertices.Count)];
        var matrices = new Matrix4x4[targets.Max(t => t.Bones.Length)];
        var low = new Vector3(float.MaxValue);
        var high = new Vector3(float.MinValue);
        var inverses = new List<Matrix4x4>();
        for (int k = 0; ; k = Math.Min(last, k + stride))
        {
            for (int i = 0; i < nodes.Length; i++)
            {
                var n = nodes[i];
                var pose = channels[i]?.Samples[k] ?? new SceneTransformSample(n.LocalPosition, n.LocalRotation, n.LocalScale);
                var local = Matrix4x4.CreateScale(pose.Scale) * Matrix4x4.CreateFromQuaternion(pose.Rotation)
                    * Matrix4x4.CreateTranslation(pose.Position);
                world[i] = parents[i] < 0 ? local : local * world[parents[i]];
            }
            // Express all branches in the same space, even for per-object clips
            // whose animated bone is a descendant of the renderer root.
            if (parents[root] >= 0 && Matrix4x4.Invert(world[parents[root]], out var toParent))
                for (int i = 0; i < world.Length; i++) world[i] *= toParent;
            if (Matrix4x4.Invert(world[root], out var inverse)) inverses.Add(inverse);
            foreach (var (index, mesh, bones) in targets)
            {
                if (bones.Length == 0)
                {
                    foreach (var v in mesh.Vertices) Include(Vector3.Transform(v, world[index]));
                    continue;
                }
                var skin = nodes[index].Deformation!;
                for (int b = 0; b < bones.Length; b++)
                    matrices[b] = bones[b] < 0 ? default : skin.Bones[b].BindPose * world[bones[b]];
                Array.Clear(positions, 0, mesh.Vertices.Count);
                foreach (var w in skin.Influences)
                    positions[w.Vertex] += Vector3.Transform(mesh.Vertices[w.Vertex], matrices[w.Bone]) * w.Weight;
                for (int v = 0; v < mesh.Vertices.Count; v++) Include(positions[v]);
                int boneRoot = skin.RootBoneId == null ? index : ids[skin.RootBoneId];
                if (Matrix4x4.Invert(world[boneRoot], out var toBone))
                    renderers.Include(nodes[index], positions.AsSpan(0, mesh.Vertices.Count), toBone);
            }
            if (k == last) break;
        }
        if (low.X > high.X || inverses.Count == 0) return default;
        var min = low;
        var max = high;
        low = new Vector3(float.MaxValue);
        high = new Vector3(float.MinValue);
        foreach (var inverse in inverses)
            for (int corner = 0; corner < 8; corner++)
                Include(Vector3.Transform(new Vector3((corner & 1) == 0 ? min.X : max.X,
                    (corner & 2) == 0 ? min.Y : max.Y, (corner & 4) == 0 ? min.Z : max.Z), inverse));
        return new SceneBounds((low + high) * .5f, (high - low) * .5f);

        void Include(Vector3 p)
        {
            low = Vector3.Min(low, p);
            high = Vector3.Max(high, p);
        }
    }
}
