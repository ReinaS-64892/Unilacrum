// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;

namespace Unilacrum.AssetBundle
{
    public static partial class PrefabBundleWriter
    {
        static void SkinnedRenderer(BinaryWriter w, NodeReferences item, SceneNode node,
            SceneDeformation skin, PrefabPlan plan, SceneMesh mesh)
        {
            RendererBase(w, item, node, plan);
            w.Write((int)(skin.Renderer?.Quality ?? SceneSkinQuality.Auto));
            w.Write(skin.Renderer?.UpdateWhenOffscreen ?? true);
            w.Write(skin.Renderer?.SkinnedMotionVectors ?? true);
            Align(w, 4);
            Reference(w, item.MeshReference);
            w.Write(skin.Bones.Count);
            foreach (var bone in skin.Bones) Reference(w, bone.NodeId.Length == 0 ? 0 : plan.Nodes[bone.NodeId].Transform);
            ObjectSnapshot? stored = null;
            if (plan.IsAvatar) node.Snapshots.TryGetValue("SkinnedMeshRenderer.settings", out stored);
            if (stored != null && stored.TypeName != "SkinnedMeshRenderer")
                throw new InvalidDataException("Invalid skinned renderer settings.");
            SnapshotField? Optional(string name) => stored?.Fields.SingleOrDefault(f => f.Name == name);
            var shapes = skin.Frames.GroupBy(frame => (frame.Name, frame.NameOccurrence)).ToArray();
            var weights = Optional("m_BlendShapeWeights");
            if (weights != null && weights.ElementType != "float")
                throw new InvalidDataException("Invalid skinned renderer weights.");
            // GetBlendShapeWeight also returns zero for trailing entries that
            // do not exist on disk. Keep edits made on the scene's frames.
            int count = weights?.Children.Count ?? shapes.Length;
            for (int i = count; i < shapes.Length; i++)
                if (shapes[i].First().Weight != 0) count = i + 1;
            w.Write(count);
            for (int i = 0; i < count; i++)
                w.Write(i < shapes.Length ? shapes[i].First().Weight : CapturedFloat(weights!.Children[i]));
            long rootBone = skin.RootBoneId == null ? 0 : plan.Nodes[skin.RootBoneId].Transform;
            if (skin.Bones.Count == 0 && Optional("m_RootBone") is { } root)
            {
                // A renderer with blend shapes alone may still have a bounds anchor.
                if (!root.IsReference || root.TypeName is not ("PPtr<Transform>" or "PPtr<$Transform>"))
                    throw new InvalidDataException("Invalid skinned renderer root bone.");
                rootBone = plan.Components.Resolve(plan, root);
            }
            Reference(w, rootBone);
            if (Optional("m_AABB") is { } box)
            {
                Vector(w, CapturedPoint(box["m_Center"], "SkinnedMeshRenderer.m_AABB.m_Center"));
                Vector(w, CapturedPoint(box["m_Extent"], "SkinnedMeshRenderer.m_AABB.m_Extent"));
            }
            else if (skin.Renderer is { } settings)
            {
                Vector(w, settings.LocalBounds.Center);
                Vector(w, settings.LocalBounds.Extents);
            }
            else
            {
                var min = mesh.Vertices.DefaultIfEmpty().Aggregate(Vector3.Min);
                var max = mesh.Vertices.DefaultIfEmpty().Aggregate(Vector3.Max);
                Vector(w, min * .5f + max * .5f);
                Vector(w, max * .5f - min * .5f);
            }
            w.Write(Optional("m_DirtyAABB")?.GetValue<bool>() ?? (skin.Renderer == null));
            Align(w, 4);
        }

        static uint ShapeHash(string name)
        {
            uint crc = uint.MaxValue;
            foreach (byte b in Encoding.UTF8.GetBytes(name))
            {
                crc ^= b;
                for (int i = 0; i < 8; i++)
                    crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0u);
            }
            return ~crc;
        }

        internal static void WriteShapes(BinaryWriter w, SceneDeformation skin, SnapshotField? shapes)
        {
            var groups = skin.Frames.GroupBy(frame => (frame.Name, frame.NameOccurrence)).ToArray();
            var frames = groups.SelectMany(g => g).ToArray();
            if (shapes != null && shapes.Children.Count != frames.Length)
                throw new InvalidDataException("Captured blend shape frame count differs from the mesh.");
            var starts = new int[frames.Length + 1];
            long countOffset = w.BaseStream.Position;
            w.Write(0);
            int count = 0;
            for (int f = 0; f < frames.Length; f++)
            {
                var frame = frames[f];
                var positions = new BlendDeltas.Cursor(frame.DeltaVertices);
                var normals = new BlendDeltas.Cursor(frame.DeltaNormals);
                var tangents = new BlendDeltas.Cursor(frame.DeltaTangents);
                while (true)
                {
                    int i = Math.Min(positions.Vertex, Math.Min(normals.Vertex, tangents.Vertex));
                    if (i == int.MaxValue) break;
                    var v = positions.Take(i);
                    var n = normals.Take(i);
                    var t = tangents.Take(i);
                    if (v == Vector3.Zero && n == Vector3.Zero && t == Vector3.Zero) continue;
                    Vector(w, v); Vector(w, n); Vector(w, t);
                    w.Write(i);
                    count++;
                }
                starts[f + 1] = count;
            }
            long end = w.BaseStream.Position;
            w.BaseStream.Position = countOffset;
            w.Write(count);
            w.BaseStream.Position = end;
            w.Write(frames.Length);
            for (int i = 0; i < frames.Length; i++)
            {
                w.Write(starts[i]);
                w.Write(starts[i + 1] - starts[i]);
                var shape = shapes?.Children[i];
                w.Write(shape?["hasNormals"].GetValue<bool>() ?? frames[i].DeltaNormals.Count != 0);
                w.Write(shape?["hasTangents"].GetValue<bool>() ?? frames[i].DeltaTangents.Count != 0);
                Align(w, 4);
            }
            w.Write(groups.Length);
            int first = 0;
            foreach (var group in groups)
            {
                Text(w, group.Key.Name);
                w.Write(ShapeHash(group.Key.Name));
                w.Write(first);
                w.Write(group.Count());
                first += group.Count();
            }
            w.Write(frames.Length);
            foreach (var frame in frames) w.Write(frame.FrameWeight);
        }

        static SceneInfluence[]? WriteDeformation(BinaryWriter w, SceneMesh mesh, SceneDeformation? skin,
            SnapshotField? shapes, SnapshotField? boneBounds)
        {
            if (skin == null)
            {
                w.Write(new byte[9 * 4]);
                return null;
            }
            WriteShapes(w, skin, shapes);
            w.Write(skin.Bones.Count);
            foreach (var bone in skin.Bones)
            {
                // Numerics uses row vectors. Store the transposed matrix in row order.
                var m = bone.BindPose;
                w.Write(m.M11); w.Write(m.M21); w.Write(m.M31); w.Write(m.M41);
                w.Write(m.M12); w.Write(m.M22); w.Write(m.M32); w.Write(m.M42);
                w.Write(m.M13); w.Write(m.M23); w.Write(m.M33); w.Write(m.M43);
                w.Write(m.M14); w.Write(m.M24); w.Write(m.M34); w.Write(m.M44);
            }
            w.Write(0L); // Bone paths are resolved by explicit Transform references
            w.Write(skin.Bones.Count);
            if (boneBounds?.Children.Count == 0) boneBounds = null;
            if (boneBounds != null && boneBounds.Children.Count != skin.Bones.Count)
                throw new InvalidDataException("Captured mesh bone bounds do not match the bind poses.");
            // Unity initializes an empty MinMaxAABB to (+Infinity, -Infinity).
            // A bone with no weighted vertices can keep this exact sentinel.
            var emptyMin = new Vector3(float.PositiveInfinity);
            var emptyMax = new Vector3(float.NegativeInfinity);
            int calculate = boneBounds == null ? skin.Bones.Count : 0;
            var min = Enumerable.Repeat(emptyMin, calculate).ToArray();
            var max = Enumerable.Repeat(emptyMax, calculate).ToArray();
            var used = new bool[skin.Bones.Count];
            var influences = skin.Influences.Count == 0 ? null : new SceneInfluence[checked(mesh.Vertices.Count * 4)];
            var ordered = skin.Influences.OrderBy(i => i.Vertex).ThenByDescending(i => i.Weight).ToArray();
            bool variable = false;
            // The sorted array already groups influences by vertex. Preserve
            // the stable weight order and normalize only the truncated sets.
            for (int start = 0, end; start < ordered.Length; start = end)
            {
                int vertex = ordered[start].Vertex;
                end = start + 1;
                while (end < ordered.Length && ordered[end].Vertex == vertex) end++;
                if (end - start > byte.MaxValue)
                    throw new NotSupportedException("Unity supports at most 255 influences per vertex.");
                float sum = 1;
                if (end - start > 4)
                {
                    variable = true;
                    double total = 0;
                    for (int i = start; i < start + 4; i++) total += ordered[i].Weight;
                    sum = (float)total;
                }
                for (int i = start; i < end; i++)
                {
                    var influence = ordered[i];
                    int slot = i - start;
                    if (slot < 4)
                        influences![vertex * 4 + slot] = new SceneInfluence(vertex, influence.Bone,
                            end - start > 4 ? influence.Weight / sum : influence.Weight);
                    int bone = influence.Bone;
                    used[bone] = true;
                    if (boneBounds != null) continue;
                    var position = Vector3.Transform(mesh.Vertices[vertex], skin.Bones[bone].BindPose);
                    min[bone] = Vector3.Min(min[bone], position);
                    max[bone] = Vector3.Max(max[bone], position);
                }
            }
            for (int i = 0; i < skin.Bones.Count; i++)
            {
                // Imported bounds can include displacement from blend shapes.
                var bounds = boneBounds?.Children[i];
                var lower = bounds == null ? min[i] : Point(bounds["m_Min"]);
                var upper = bounds == null ? max[i] : Point(bounds["m_Max"]);
                if (used[i] || lower != emptyMin || upper != emptyMax)
                {
                    CheckPoint(lower, "Mesh.m_BonesAABB", "m_Min", i);
                    CheckPoint(upper, "Mesh.m_BonesAABB", "m_Max", i);
                }
                Vector(w, lower); Vector(w, upper);
            }
            if (variable) WriteVariableWeights(w, mesh.Vertices.Count, ordered);
            else w.Write(0);
            return influences;
        }

        static Vector3 Point(SnapshotField p) =>
            new(p["x"].GetValue<float>(), p["y"].GetValue<float>(), p["z"].GetValue<float>());

        static Vector3 CapturedPoint(SnapshotField p, string path)
        {
            var v = Point(p);
            CheckPoint(v, path);
            return v;
        }

        static void CheckPoint(Vector3 v, string path, string? member = null, int index = 0)
        {
            string? axis = !float.IsFinite(v.X) ? "x" : !float.IsFinite(v.Y) ? "y" : !float.IsFinite(v.Z) ? "z" : null;
            if (axis == null) return;
            if (member != null) path += $"[{index}].{member}";
            throw new InvalidDataException($"Non-finite {path}.{axis}.");
        }

        // Offsets (including a sentinel) and packed UNorm16 weight / UInt16 bone pairs.
        static void WriteVariableWeights(BinaryWriter w, int vertices, SceneInfluence[] ordered)
        {
            int first = checked(vertices + 1);
            w.Write(checked(first + ordered.Length));
            int cursor = 0;
            for (int v = 0; v <= vertices; v++)
            {
                while (cursor < ordered.Length && ordered[cursor].Vertex < v) cursor++;
                w.Write(first + cursor);
            }
            int remaining = 0;
            for (int i = 0; i < ordered.Length; i++)
            {
                var influence = ordered[i];
                if (i == 0 || ordered[i - 1].Vertex != influence.Vertex) remaining = ushort.MaxValue;
                int weight = i + 1 == ordered.Length || ordered[i + 1].Vertex != influence.Vertex
                    ? remaining : Math.Min(remaining, (int)Math.Round(influence.Weight * ushort.MaxValue));
                w.Write(checked((ushort)influence.Bone));
                w.Write((ushort)weight);
                remaining -= weight;
            }
        }
    }
}
