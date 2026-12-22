using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Google.Protobuf.Collections;

namespace Unilacrum
{
    public sealed class SceneBone
    {
        public string NodeId { get; }
        public Matrix4x4 BindPose { get; }

        public SceneBone(string nodeId, Matrix4x4 bindPose)
        {
            NodeId = nodeId ?? throw new ArgumentNullException(nameof(nodeId));
            BindPose = bindPose;
        }
    }

    public readonly struct SceneInfluence
    {
        public int Vertex { get; }
        public int Bone { get; }
        public float Weight { get; }

        public SceneInfluence(int vertex, int bone, float weight)
        {
            Vertex = vertex;
            Bone = bone;
            Weight = weight;
        }
    }

    public sealed class SceneBlendFrame
    {
        public string Name { get; }
        public float FrameWeight { get; }
        public IReadOnlyList<Vector3> DeltaVertices { get; }
        public IReadOnlyList<Vector3> DeltaNormals { get; }
        public IReadOnlyList<Vector3> DeltaTangents { get; }
        public float Weight { get; }

        public SceneBlendFrame(string name, float frameWeight, IEnumerable<Vector3> deltaVertices,
            IEnumerable<Vector3>? deltaNormals = null, IEnumerable<Vector3>? deltaTangents = null, float weight = 0)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            FrameWeight = frameWeight;
            DeltaVertices = Array.AsReadOnly(deltaVertices.ToArray());
            DeltaNormals = deltaNormals == null ? Array.Empty<Vector3>() : Array.AsReadOnly(deltaNormals.ToArray());
            DeltaTangents = deltaTangents == null ? Array.Empty<Vector3>() : Array.AsReadOnly(deltaTangents.ToArray());
            Weight = weight;
        }
    }

    public sealed class SceneDeformation
    {
        public IReadOnlyList<SceneBone> Bones { get; }
        public IReadOnlyList<SceneInfluence> Influences { get; }
        public IReadOnlyList<SceneBlendFrame> Frames { get; }
        public string? RootBoneId { get; }

        internal SceneDeformation(IEnumerable<SceneBone> bones, IEnumerable<SceneInfluence> influences,
            IEnumerable<SceneBlendFrame> frames, string? rootBoneId)
        {
            Bones = Array.AsReadOnly(bones.ToArray());
            Influences = Array.AsReadOnly(influences.ToArray());
            Frames = Array.AsReadOnly(frames.ToArray());
            RootBoneId = string.IsNullOrEmpty(rootBoneId) ? null : rootBoneId;
        }

        internal bool IsEmpty => Bones.Count == 0 && Influences.Count == 0 && Frames.Count == 0 && RootBoneId == null;

        internal static SceneDeformation? FromWire(Wire.Deformation? data)
        {
            if (data == null) return null;
            var deformation = new SceneDeformation(data.Bones.Select(ReadBone),
                data.Influences.Select(i => new SceneInfluence(i.Vertex, i.Bone, i.Weight)),
                data.Frames.Select(f => new SceneBlendFrame(f.Name, f.FrameWeight, ReadDeltas(f.DeltaVertices),
                    ReadDeltas(f.DeltaNormals), ReadDeltas(f.DeltaTangents), f.Weight)), data.RootBoneId);
            return deformation.IsEmpty ? null : deformation;
        }

        internal Wire.Deformation ToWire()
        {
            var data = new Wire.Deformation { RootBoneId = RootBoneId ?? "" };
            foreach (var bone in Bones)
            {
                var entry = new Wire.Deformation.Types.Bone { NodeId = bone.NodeId };
                var m = bone.BindPose;
                entry.BindPose.AddRange(new[]
                {
                    m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
                    m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44
                });
                data.Bones.Add(entry);
            }
            foreach (var influence in Influences)
                data.Influences.Add(new Wire.Deformation.Types.Influence
                {
                    Vertex = influence.Vertex, Bone = influence.Bone, Weight = influence.Weight
                });
            foreach (var frame in Frames)
            {
                var entry = new Wire.Deformation.Types.BlendFrame
                {
                    Name = frame.Name, FrameWeight = frame.FrameWeight, Weight = frame.Weight
                };
                WriteDeltas(entry.DeltaVertices, frame.DeltaVertices);
                WriteDeltas(entry.DeltaNormals, frame.DeltaNormals);
                WriteDeltas(entry.DeltaTangents, frame.DeltaTangents);
                data.Frames.Add(entry);
            }
            return data;
        }

        private static SceneBone ReadBone(Wire.Deformation.Types.Bone bone)
        {
            var m = bone.BindPose;
            if (m.Count != 16) throw new InvalidDataException($"Invalid bind pose for bone '{bone.NodeId}'.");
            return new SceneBone(bone.NodeId, new Matrix4x4(
                m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7],
                m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]));
        }

        private static IEnumerable<Vector3> ReadDeltas(RepeatedField<float> values)
        {
            if (values.Count % 3 != 0) throw new InvalidDataException("Expected xyz blend frame deltas.");
            for (int i = 0; i < values.Count; i += 3)
                yield return new Vector3(values[i], values[i + 1], values[i + 2]);
        }

        private static void WriteDeltas(RepeatedField<float> values, IReadOnlyList<Vector3> deltas)
        {
            foreach (var delta in deltas)
            {
                values.Add(delta.X);
                values.Add(delta.Y);
                values.Add(delta.Z);
            }
        }
    }

    public sealed partial class SceneNode
    {
        public SceneDeformation? Deformation { get; private set; }

        public void SetDeformation(IEnumerable<SceneBone> bones, IEnumerable<SceneInfluence> influences,
            IEnumerable<SceneBlendFrame> frames, string? rootBoneId = null)
        {
            var deformation = new SceneDeformation(bones, influences, frames, rootBoneId);
            Data.Deformation = deformation.IsEmpty ? null : deformation.ToWire();
            Deformation = deformation.IsEmpty ? null : deformation;
        }
    }

    public sealed partial class SceneDocument
    {
        private void ValidateDeformations(HashSet<string> nodeIds)
        {
            foreach (var node in nodes)
            {
                if (node.Deformation is not { } deformation) continue;
                if (!meshes.TryGetValue(node.MeshId, out var mesh))
                    throw new InvalidDataException($"Deformation on '{node.Id}' requires an embedded mesh.");
                if (deformation.RootBoneId is { } root &&
                    (deformation.Bones.Count == 0 || !nodeIds.Contains(root)))
                    throw new InvalidDataException($"Invalid root bone '{root}' on '{node.Id}'.");
                foreach (var bone in deformation.Bones)
                {
                    if (!nodeIds.Contains(bone.NodeId))
                        throw new InvalidDataException($"Unresolved bone '{bone.NodeId}' on '{node.Id}'.");
                    if (!Finite(bone.BindPose))
                        throw new InvalidDataException($"Non-finite bind pose for '{bone.NodeId}' on '{node.Id}'.");
                }
                ValidateInfluences(node.Id, deformation, mesh.Vertices.Count);
                ValidateFrames(node.Id, deformation.Frames, mesh.Vertices.Count);
                if (Manifest.Minor < 9) Manifest.Minor = 9;
            }
        }

        private static void ValidateInfluences(string nodeId, SceneDeformation deformation, int vertexCount)
        {
            if (deformation.Bones.Count != 0 && deformation.Influences.Count == 0)
                throw new InvalidDataException($"Missing skin weights on '{nodeId}'.");
            var seen = new HashSet<(int Vertex, int Bone)>();
            var totals = new Dictionary<int, double>();
            foreach (var influence in deformation.Influences)
            {
                if (influence.Vertex < 0 || influence.Vertex >= vertexCount ||
                    influence.Bone < 0 || influence.Bone >= deformation.Bones.Count ||
                    !(influence.Weight > 0 && influence.Weight <= 1) || !seen.Add((influence.Vertex, influence.Bone)))
                    throw new InvalidDataException($"Invalid skin influence on '{nodeId}' at vertex {influence.Vertex} and bone {influence.Bone}.");
                totals.TryGetValue(influence.Vertex, out double total);
                totals[influence.Vertex] = total + influence.Weight;
            }
            foreach (var total in totals)
                if (Math.Abs(total.Value - 1) > 0.0001)
                    throw new InvalidDataException($"Skin weights on '{nodeId}' at vertex {total.Key} must sum to one.");
        }

        private static void ValidateFrames(string nodeId, IReadOnlyList<SceneBlendFrame> frames, int vertexCount)
        {
            var previous = new Dictionary<string, SceneBlendFrame>(StringComparer.Ordinal);
            foreach (var frame in frames)
            {
                if (string.IsNullOrWhiteSpace(frame.Name) || !float.IsFinite(frame.FrameWeight) || !float.IsFinite(frame.Weight) ||
                    !ValidDeltas(frame.DeltaVertices, vertexCount, optional: false) ||
                    !ValidDeltas(frame.DeltaNormals, vertexCount, optional: true) ||
                    !ValidDeltas(frame.DeltaTangents, vertexCount, optional: true))
                    throw new InvalidDataException($"Invalid blend frame '{frame.Name}' on '{nodeId}'.");
                if (previous.TryGetValue(frame.Name, out var prior) &&
                    (prior.FrameWeight >= frame.FrameWeight || prior.Weight != frame.Weight))
                    throw new InvalidDataException($"Inconsistent frame order or renderer weight for blend shape '{frame.Name}' on '{nodeId}'.");
                previous[frame.Name] = frame;
            }
        }

        private static bool ValidDeltas(IReadOnlyList<Vector3> deltas, int vertexCount, bool optional) =>
            (deltas.Count == vertexCount || optional && deltas.Count == 0) && deltas.All(Finite);

        private static bool Finite(Matrix4x4 m) =>
            float.IsFinite(m.M11) && float.IsFinite(m.M12) && float.IsFinite(m.M13) && float.IsFinite(m.M14) &&
            float.IsFinite(m.M21) && float.IsFinite(m.M22) && float.IsFinite(m.M23) && float.IsFinite(m.M24) &&
            float.IsFinite(m.M31) && float.IsFinite(m.M32) && float.IsFinite(m.M33) && float.IsFinite(m.M34) &&
            float.IsFinite(m.M41) && float.IsFinite(m.M42) && float.IsFinite(m.M43) && float.IsFinite(m.M44);
    }
}
