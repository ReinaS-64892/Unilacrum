// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using N = System.Numerics;

namespace Unilacrum.Unity
{
    public static partial class UnityScene
    {
        /// <summary>Captures the imported mesh, including generated UVs and vertex splits, without changing its importer.</summary>
        public static SceneMesh CaptureMesh(SceneDocument scene, string id, Mesh source)
        {
            if (scene == null) throw new ArgumentNullException(nameof(scene));
            if (!source) throw new ArgumentNullException(nameof(source));
            if (Application.isPlaying && !source.isReadable)
                throw new InvalidOperationException("Capture non-readable assets in the Editor outside play mode.");
            var indices = new List<int>();
            var counts = new List<int>();
            var quads = new List<int>();
            for (int i = 0; i < source.subMeshCount; i++)
            {
                int start = indices.Count;
                var part = source.GetIndices(i);
                switch (source.GetTopology(i))
                {
                    case MeshTopology.Triangles:
                        indices.AddRange(part);
                        break;
                    case MeshTopology.Quads:
                        if (part.Length != 0) quads.Add(i);
                        for (int j = 0; j < part.Length; j += 4)
                        {
                            indices.Add(part[j]);
                            indices.Add(part[j + 1]);
                            indices.Add(part[j + 2]);
                            indices.Add(part[j]);
                            indices.Add(part[j + 2]);
                            indices.Add(part[j + 3]);
                        }
                        break;
                    default:
                        throw new NotSupportedException("Expected triangle or quad submeshes.");
                }
                counts.Add(indices.Count - start);
            }
            var channels = new Dictionary<int, IReadOnlyList<N.Vector2>>();
            var values = new List<Vector2>();
            for (int channel = 0; channel < 8; channel++)
            {
                var attribute = (VertexAttribute)((int)VertexAttribute.TexCoord0 + channel);
                if (!source.HasVertexAttribute(attribute)) continue;
                if (source.GetVertexAttributeDimension(attribute) != 2)
                    throw new NotSupportedException("Expected two-dimensional mesh UVs.");
                source.GetUVs(channel, values);
                channels.Add(channel, values.Select(v => new N.Vector2(v.x, v.y)).ToArray());
            }
            channels.TryGetValue(0, out var uv0);
            channels.Remove(0);
            return scene.AddMesh(id, source.vertices.Select(MeshVector), indices,
                source.normals.Select(MeshVector), source.tangents.Select(t => new N.Vector4(t.x, t.y, t.z, t.w)),
                source.colors.Select(c => new N.Vector4(c.r, c.g, c.b, c.a)), uv0,
                counts.Count == 1 ? null : counts, channels, quads, source.isReadable,
                source.indexFormat == IndexFormat.UInt32, source.name);
        }

        private static N.Vector3 MeshVector(Vector3 v) => new N.Vector3(v.x, v.y, v.z);

        /// <summary>Captures skin and blend shapes using the same vertex order as CaptureMesh.</summary>
        public static void CaptureDeformation(SceneNode node, SkinnedMeshRenderer renderer, Func<Transform, string> nodeId)
        {
            if (node == null) throw new ArgumentNullException(nameof(node));
            if (!renderer || !renderer.sharedMesh) throw new ArgumentException("Missing skinned mesh.", nameof(renderer));
            var mesh = renderer.sharedMesh;
            if (Application.isPlaying && !mesh.isReadable)
                throw new InvalidOperationException("Capture non-readable assets in the Editor outside play mode.");
            var bones = renderer.bones;
            var matrices = mesh.bindposes;
            if (matrices.Length != bones.Length) throw new InvalidDataException("Bone and bind pose counts differ.");
            var bindings = new SceneBone[bones.Length];
            for (int i = 0; i < bones.Length; i++)
            {
                var m = matrices[i];
                bindings[i] = new SceneBone(nodeId(bones[i]), new N.Matrix4x4(
                    m.m00, m.m10, m.m20, m.m30, m.m01, m.m11, m.m21, m.m31,
                    m.m02, m.m12, m.m22, m.m32, m.m03, m.m13, m.m23, m.m33));
            }
            var influences = new List<SceneInfluence>();
            if (bones.Length != 0)
            {
                var counts = mesh.GetBonesPerVertex();
                var weights = mesh.GetAllBoneWeights();
                int offset = 0;
                for (int i = 0; i < counts.Length; i++)
                    for (int j = 0; j < counts[i]; j++)
                    {
                        var weight = weights[offset++];
                        influences.Add(new SceneInfluence(i, weight.boneIndex, weight.weight));
                    }
            }
            var frames = new List<SceneBlendFrame>();
            var names = new Dictionary<string, int>(StringComparer.Ordinal);
            var delta = new Vector3[mesh.vertexCount];
            var normals = new Vector3[mesh.vertexCount];
            var tangents = new Vector3[mesh.vertexCount];
            for (int shape = 0; shape < mesh.blendShapeCount; shape++)
            {
                string name = mesh.GetBlendShapeName(shape);
                names.TryGetValue(name, out int occurrence);
                names[name] = occurrence + 1;
                for (int frame = 0; frame < mesh.GetBlendShapeFrameCount(shape); frame++)
                {
                    mesh.GetBlendShapeFrameVertices(shape, frame, delta, normals, tangents);
                    frames.Add(new SceneBlendFrame(name, occurrence, mesh.GetBlendShapeFrameWeight(shape, frame),
                        delta.Select(MeshVector), normals.Select(MeshVector), tangents.Select(MeshVector),
                        renderer.GetBlendShapeWeight(shape)));
                }
            }
            static SceneBounds Box(Bounds b) => new SceneBounds(MeshVector(b.center), MeshVector(b.extents));
            node.SetDeformation(bindings, influences, frames,
                bones.Length != 0 && renderer.rootBone ? nodeId(renderer.rootBone) : null,
                new SceneSkinnedRenderer(Box(mesh.bounds), Box(renderer.localBounds), renderer.updateWhenOffscreen,
                    renderer.skinnedMotionVectors, (SceneSkinQuality)renderer.quality));
        }
    }
}
