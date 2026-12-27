// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BundleCompatibility;
using UnityEngine;
using Object = UnityEngine.Object;

// Order by position and bone name so importer-specific indices do not affect comparison.
static class SkinFixture
{
    public static Snapshot Read(string asset, GameObject prefab)
    {
        if (!prefab) throw new InvalidDataException("Missing skinned prefab " + asset);
        var instance = Object.Instantiate(prefab);
        var baked = new Mesh();
        try
        {
            var renderer = instance.GetComponentsInChildren<SkinnedMeshRenderer>(true).Single();
            var mesh = renderer.sharedMesh;
            var bounds = new[] { mesh.bounds.center, mesh.bounds.extents, renderer.localBounds.center, renderer.localBounds.extents }
                .SelectMany(v => new[] { v.x, v.y, v.z }).ToArray();
            var settings = new[] { (int)renderer.quality, renderer.updateWhenOffscreen ? 1 : 0, renderer.skinnedMotionVectors ? 1 : 0 };
            var bones = renderer.bones;
            var matrices = mesh.bindposes;
            var vertices = mesh.vertices;
            int shapeCount = Fixtures.ShapeCount(prefab.name);
            bool hasBones = prefab.name != "VisibilityOnlyShape";
            bool hasWeights = hasBones && prefab.name is not ("NoCluster0" or "NoCluster2");
            int expectedVertices = prefab.name switch
            {
                "Joined" => 4,
                "DifferentSkin" or "DifferentShape" or "Converge" or "NormalSplit" => 5,
                "Diverge" or "LaterSplit" or "EarlySplit" or "Inbetween" or "ShapeFallback" or "ShapeWeights" or "SharedName" => 6,
                _ => 3
            };
            if (!renderer.enabled ||
                (renderer.rootBone != null) != hasBones || vertices.Length != expectedVertices || mesh.blendShapeCount != shapeCount ||
                matrices.Length != bones.Length || bones.Any(b => !b || !b.IsChildOf(instance.transform)))
                throw new InvalidDataException("Incomplete skinned renderer in " + asset);
            var counts = mesh.GetBonesPerVertex();
            // Break position ties with the attributes that split the duplicate control points.
            var motion = new Vector3[vertices.Length];
            if (prefab.name == "DifferentShape")
                mesh.GetBlendShapeFrameVertices(0, 0, motion, null, null);
            if (shapeCount == 2 || prefab.name == "Inbetween")
            {
                if (prefab.name == "NormalSplit") mesh.GetBlendShapeFrameVertices(1, 0, new Vector3[vertices.Length], motion, null);
                else mesh.GetBlendShapeFrameVertices(0, 0, new Vector3[vertices.Length], null, motion);
            }
            var tangents = mesh.tangents;
            int[] order = Enumerable.Range(0, vertices.Length).OrderBy(i => vertices[i].x)
                .ThenBy(i => vertices[i].y).ThenBy(i => vertices[i].z)
                .ThenBy(i => hasWeights ? counts[i] : 0).ThenBy(i => motion[i].y).ThenBy(i => motion[i].x)
                .ThenBy(i => tangents.Length > 0 ? tangents[i].y : 0).ToArray();
            var jointOrder = Enumerable.Range(0, bones.Length).OrderBy(i => bones[i].name, StringComparer.Ordinal).ToArray();
            var names = new List<string> { prefab.name, renderer.name, renderer.rootBone ? renderer.rootBone.name : "" };
            var poses = new List<float>();
            foreach (int i in jointOrder)
            {
                names.Add(bones[i].name);
                for (int k = 0; k < 16; k++) poses.Add(matrices[i][k]);
            }
            var weights = mesh.GetAllBoneWeights();
            if (hasWeights != (weights.Length > 0)) throw new InvalidDataException("Unexpected skin weights in " + asset);
            var sizes = new List<int>();
            var values = new List<float>();
            foreach (int i in order)
            {
                if (!hasWeights) break;
                sizes.Add(counts[i]);
                int start = 0;
                for (int j = 0; j < i; j++) start += counts[j];
                var vertexWeights = new float[bones.Length];
                for (int j = 0; j < counts[i]; j++)
                {
                    var weight = weights[start + j];
                    vertexWeights[weight.boneIndex] = weight.weight;
                }
                foreach (int j in jointOrder) values.Add(vertexWeights[j]);
            }
            void Append(List<float> destination, Vector3[] vectors)
            {
                foreach (int i in order)
                {
                    var v = vectors[i];
                    destination.Add(v.x); destination.Add(v.y); destination.Add(v.z);
                }
            }
            var shapes = new List<float>();
            sizes.Add(shapeCount);
            Append(shapes, vertices);
            if (prefab.name is "Converge" or "Diverge")
            {
                if (tangents.Length != vertices.Length) throw new InvalidDataException("Missing base tangents.");
                foreach (int i in order)
                {
                    var t = tangents[i];
                    shapes.Add(t.x); shapes.Add(t.y); shapes.Add(t.z); shapes.Add(t.w);
                }
            }
            for (int channel = 0; channel < shapeCount; channel++)
            {
                string name = mesh.GetBlendShapeName(channel);
                if (mesh.GetBlendShapeIndex(name) != (prefab.name == "SharedName" ? 0 : channel)) throw new InvalidDataException("Shape lookup failed.");
                names.Add(name);
                shapes.Add(renderer.GetBlendShapeWeight(channel));
                int frames = mesh.GetBlendShapeFrameCount(channel);
                sizes.Add(frames);
                for (int frame = 0; frame < frames; frame++)
                {
                    shapes.Add(mesh.GetBlendShapeFrameWeight(channel, frame));
                    var dv = new Vector3[vertices.Length];
                    var dn = new Vector3[vertices.Length];
                    var dt = new Vector3[vertices.Length];
                    mesh.GetBlendShapeFrameVertices(channel, frame, dv, dn, dt);
                    Append(shapes, dv); Append(shapes, dn); Append(shapes, dt);
                }
            }
            var positions = new List<float>();
            void Bake()
            {
                renderer.BakeMesh(baked);
                Append(positions, baked.vertices);
            }
            Bake();
            for (int i = 0; i < jointOrder.Length; i++)
            {
                var bone = bones[jointOrder[i]];
                bone.localRotation *= Quaternion.AngleAxis(5 * (i + 1), Vector3.forward);
                bone.localPosition += new Vector3(.01f * i, 0, .02f * (i + 1));
            }
            for (int channel = 0; channel < shapeCount; channel++) renderer.SetBlendShapeWeight(channel, 0);
            Bake();
            for (int channel = 0; channel < shapeCount; channel++)
            {
                foreach (float weight in new[] { 25f, 50f, 75f, 100f })
                {
                    renderer.SetBlendShapeWeight(channel, weight);
                    Bake();
                }
                renderer.SetBlendShapeWeight(channel, 0);
            }
            if (shapeCount > 1)
            {
                for (int channel = 0; channel < shapeCount; channel++) renderer.SetBlendShapeWeight(channel, 50);
                Bake();
            }
            return new Snapshot
            {
                skinBounds = bounds, skinSettings = settings,
                asset = asset, skinNames = names.ToArray(), skinCounts = sizes.ToArray(),
                bindPoses = poses.ToArray(), boneWeights = values.ToArray(),
                shapeValues = shapes.ToArray(), bakedPositions = positions.ToArray()
            };
        }
        finally
        {
            Object.DestroyImmediate(baked);
            Object.DestroyImmediate(instance);
        }
    }
}
