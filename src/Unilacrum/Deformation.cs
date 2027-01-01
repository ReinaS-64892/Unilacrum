// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace Unilacrum
{
    public sealed class SceneBone
    {
        /// <summary>An empty ID represents an explicit null Transform in the bone palette.</summary>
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
        /// <summary>Zero for the first channel of this name. Shared by all its frames.</summary>
        public int NameOccurrence { get; }
        public float FrameWeight { get; }
        public IReadOnlyList<Vector3> DeltaVertices { get; }
        public IReadOnlyList<Vector3> DeltaNormals { get; }
        public IReadOnlyList<Vector3> DeltaTangents { get; }
        public float Weight { get; }

        internal SceneBlendFrame(string name, int occurrence, float frameWeight, float weight,
            ReadOnlySpan<Vector3> vertices, ReadOnlySpan<Vector3> normals, ReadOnlySpan<Vector3> tangents)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            NameOccurrence = occurrence;
            FrameWeight = frameWeight;
            Weight = weight;
            DeltaVertices = BlendDeltas.FreezeSpan(vertices);
            DeltaNormals = BlendDeltas.FreezeSpan(normals);
            DeltaTangents = BlendDeltas.FreezeSpan(tangents);
        }

        public SceneBlendFrame(string name, float frameWeight, IEnumerable<Vector3> deltaVertices,
            IEnumerable<Vector3>? deltaNormals = null, IEnumerable<Vector3>? deltaTangents = null, float weight = 0)
            : this(name, 0, frameWeight, deltaVertices, deltaNormals, deltaTangents, weight) { }

        public SceneBlendFrame(string name, int nameOccurrence, float frameWeight, IEnumerable<Vector3> deltaVertices,
            IEnumerable<Vector3>? deltaNormals = null, IEnumerable<Vector3>? deltaTangents = null, float weight = 0)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            NameOccurrence = nameOccurrence;
            FrameWeight = frameWeight;
            DeltaVertices = BlendDeltas.Freeze(deltaVertices);
            DeltaNormals = deltaNormals == null ? Array.Empty<Vector3>() : BlendDeltas.Freeze(deltaNormals);
            DeltaTangents = deltaTangents == null ? Array.Empty<Vector3>() : BlendDeltas.Freeze(deltaTangents);
            Weight = weight;
        }
    }

    public sealed class SceneDeformation
    {
        public IReadOnlyList<SceneBone> Bones { get; }
        public IReadOnlyList<SceneInfluence> Influences { get; }
        public IReadOnlyList<SceneBlendFrame> Frames { get; }
        public string? RootBoneId { get; }
        public SceneSkinnedRenderer? Renderer { get; }

        /// <summary>Present when a MeshFilter retains blend shapes without a skinned renderer.</summary>
        public SceneBounds? StaticMeshBounds { get; }

        internal SceneDeformation(IEnumerable<SceneBone> bones, IEnumerable<SceneInfluence> influences,
            IEnumerable<SceneBlendFrame> frames, string? rootBoneId, SceneSkinnedRenderer? renderer,
            SceneBounds? staticMeshBounds = null)
        {
            StaticMeshBounds = staticMeshBounds;
            Renderer = renderer;
            Bones = Array.AsReadOnly(bones.ToArray());
            Influences = Array.AsReadOnly(influences.ToArray());
            Frames = Array.AsReadOnly(frames.ToArray());
            RootBoneId = string.IsNullOrEmpty(rootBoneId) ? null : rootBoneId;
            if (staticMeshBounds != null && (Bones.Count != 0 || Influences.Count != 0 || Frames.Count == 0 ||
                RootBoneId != null || renderer != null))
                throw new InvalidDataException("Static blend shapes require frames without skinning.");
        }

        internal bool IsEmpty => Bones.Count == 0 && Influences.Count == 0 && Frames.Count == 0 && RootBoneId == null && Renderer == null;

        internal static SceneDeformation? FromWire(Wire.Deformation? data)
        {
            if (data == null) return null;
            var deformation = new SceneDeformation(data.Bones.Select(ReadBone),
                data.Influences.Select(i => new SceneInfluence(i.Vertex, i.Bone, i.Weight)),
                data.Frames.Select(f => new SceneBlendFrame(f.Name, f.NameOccurrence, f.FrameWeight, BlendDeltas.Read(f.DeltaVertices, f.SparseVertices),
                    BlendDeltas.Read(f.DeltaNormals, f.SparseNormals), BlendDeltas.Read(f.DeltaTangents, f.SparseTangents), f.Weight)), data.RootBoneId,
                data.Renderer == null ? null : SceneSkinnedRenderer.FromWire(data.Renderer),
                data.StaticMeshBounds.Count == 0 ? null : SceneBounds.FromWire(data.StaticMeshBounds));
            return deformation.IsEmpty ? null : deformation;
        }

        internal Wire.Deformation ToWire()
        {
            var data = new Wire.Deformation { RootBoneId = RootBoneId ?? "", Renderer = Renderer?.ToWire() };
            if (StaticMeshBounds is { } bounds) data.StaticMeshBounds.Add(bounds.ToWire());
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
                    Name = frame.Name, NameOccurrence = frame.NameOccurrence, FrameWeight = frame.FrameWeight, Weight = frame.Weight
                };
                entry.SparseVertices = BlendDeltas.Write(entry.DeltaVertices, frame.DeltaVertices);
                entry.SparseNormals = BlendDeltas.Write(entry.DeltaNormals, frame.DeltaNormals);
                entry.SparseTangents = BlendDeltas.Write(entry.DeltaTangents, frame.DeltaTangents);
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
    }

    public sealed partial class SceneNode
    {
        public SceneDeformation? Deformation { get; private set; }

        public void SetStaticBlendShapes(IEnumerable<SceneBlendFrame> frames, SceneBounds meshBounds)
        {
            var deformation = new SceneDeformation(Array.Empty<SceneBone>(), Array.Empty<SceneInfluence>(),
                frames, null, null, meshBounds);
            Data.Deformation = deformation.ToWire();
            Deformation = deformation;
        }

        public void SetDeformation(IEnumerable<SceneBone> bones, IEnumerable<SceneInfluence> influences,
            IEnumerable<SceneBlendFrame> frames, string? rootBoneId = null) =>
            SetDeformation(bones, influences, frames, rootBoneId, null);

        public void SetDeformation(IEnumerable<SceneBone> bones, IEnumerable<SceneInfluence> influences,
            IEnumerable<SceneBlendFrame> frames, string? rootBoneId, SceneSkinnedRenderer? renderer)
        {
            var deformation = new SceneDeformation(bones, influences, frames, rootBoneId, renderer);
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
                    if (bone.NodeId.Length != 0 && !nodeIds.Contains(bone.NodeId))
                        throw new InvalidDataException($"Unresolved bone '{bone.NodeId}' on '{node.Id}'.");
                    if (!Finite(bone.BindPose))
                        throw new InvalidDataException($"Non-finite bind pose for '{bone.NodeId}' on '{node.Id}'.");
                }
                if (deformation.StaticMeshBounds != null && Manifest.Minor < 67) Manifest.Minor = 67;
                if (deformation.Renderer != null && Manifest.Minor < 59) Manifest.Minor = 59;
                if (deformation.Bones.Count != 0 && deformation.Influences.Count == 0)
                {
                    if (deformation.Renderer == null) throw new InvalidDataException($"Missing skin weights on '{node.Id}'.");
                    if (Manifest.Minor < 63) Manifest.Minor = 63;
                }
                ValidateInfluences(node.Id, deformation, mesh.Vertices.Count);
                ValidateFrames(node.Id, deformation.Frames, mesh.Vertices.Count);
                if (Manifest.Minor < 37 && deformation.Frames.Any(f => f.NameOccurrence != 0))
                    Manifest.Minor = 37;
                if (Manifest.Minor < 13 && node.Data.Deformation.Frames.Any(f =>
                    f.SparseVertices != null || f.SparseNormals != null || f.SparseTangents != null))
                    Manifest.Minor = 13;
                if (Manifest.Minor < 9) Manifest.Minor = 9;
            }
        }

        private static void ValidateInfluences(string nodeId, SceneDeformation deformation, int vertexCount)
        {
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
            var previous = new Dictionary<(string, int), SceneBlendFrame>();
            foreach (var frame in frames)
            {
                if (string.IsNullOrWhiteSpace(frame.Name) || !float.IsFinite(frame.FrameWeight) || !float.IsFinite(frame.Weight) ||
                    !ValidDeltas(frame.DeltaVertices, vertexCount, optional: false) ||
                    !ValidDeltas(frame.DeltaNormals, vertexCount, optional: true) ||
                    !ValidDeltas(frame.DeltaTangents, vertexCount, optional: true))
                    throw new InvalidDataException($"Invalid blend frame '{frame.Name}' on '{nodeId}'.");
                var key = (frame.Name, frame.NameOccurrence);
                if (frame.NameOccurrence < 0 || (frame.NameOccurrence > 0 &&
                    !previous.ContainsKey((frame.Name, frame.NameOccurrence - 1))))
                    throw new InvalidDataException($"Invalid channel occurrence for blend shape '{frame.Name}' on '{nodeId}'.");
                // Unity preserves FBX frame order, including equal and decreasing weights.
                if (previous.TryGetValue(key, out var prior) && prior.Weight != frame.Weight)
                    throw new InvalidDataException($"Inconsistent renderer weight for blend shape '{frame.Name}' on '{nodeId}'.");
                previous[key] = frame;
            }
        }

        private static bool ValidDeltas(IReadOnlyList<Vector3> deltas, int vertexCount, bool optional) =>
            (deltas.Count == vertexCount || optional && deltas.Count == 0) && (deltas is BlendDeltas || deltas.All(Finite));

        private static bool Finite(Matrix4x4 m) =>
            float.IsFinite(m.M11) && float.IsFinite(m.M12) && float.IsFinite(m.M13) && float.IsFinite(m.M14) &&
            float.IsFinite(m.M21) && float.IsFinite(m.M22) && float.IsFinite(m.M23) && float.IsFinite(m.M24) &&
            float.IsFinite(m.M31) && float.IsFinite(m.M32) && float.IsFinite(m.M33) && float.IsFinite(m.M34) &&
            float.IsFinite(m.M41) && float.IsFinite(m.M42) && float.IsFinite(m.M43) && float.IsFinite(m.M44);
    }
}
