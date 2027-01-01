// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using UnityEngine.Animations;
using UnityEngine.Playables;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unilacrum;
using Unilacrum.Unity;
using UnityEditor;
using UnityEngine;

public static class DeformedProbe
{
    private const string SourcePath = "Assets/Deformed.fbx";
    private const string PackagePath = "Deformed.ulac";
    private const float Tolerance = 0.0001f;

    [Serializable]
    private sealed class Observation
    {
        public string rootName;
        public string rendererName;
        public string rootBoneName;
        public string[] boneNames;
        public BindPose[] bindposes;
        public VertexWeight[] boneWeights;
        public Vector3[] positions;
        public Vector4[] tangents;
        public Shape[] blendShapes;
    }

    [Serializable]
    private sealed class BindPose
    {
        public float[] values = new float[16];

        public BindPose(Matrix4x4 matrix)
        {
            for (int row = 0; row < 4; row++)
                for (int column = 0; column < 4; column++)
                    values[row * 4 + column] = matrix[row, column];
        }
    }

    [Serializable]
    private sealed class VertexWeight
    {
        public int[] indices;
        public float[] weights;

        public VertexWeight(BoneWeight value)
        {
            indices = new[] { value.boneIndex0, value.boneIndex1, value.boneIndex2, value.boneIndex3 };
            weights = new[] { value.weight0, value.weight1, value.weight2, value.weight3 };
        }
    }

    [Serializable]
    private sealed class Shape
    {
        public string name;
        public float initialWeight;
        public Frame[] frames;
    }

    [Serializable]
    private sealed class Frame
    {
        public float weight;
        public Vector3[] deltaVertices;
        public Vector3[] deltaNormals;
        public Vector3[] deltaTangents;
    }

    public static void Dump()
    {
        var observation = Observe(AssetDatabase.LoadAssetAtPath<GameObject>(SourcePath), SourcePath);
        File.WriteAllText("deformation.json", JsonUtility.ToJson(observation, true));
    }

    private static void VerifyConstraints()
    {
        static (Axis axes, Vector3 rest, Vector3 offset) Values(IConstraint c) => c switch
        {
            PositionConstraint p => (p.translationAxis, p.translationAtRest, p.translationOffset),
            RotationConstraint r => (r.rotationAxis, r.rotationAtRest, r.rotationOffset),
            ParentConstraint parent => (parent.translationAxis, parent.translationAtRest, Vector3.zero),
            AimConstraint aim => (aim.rotationAxis, aim.rotationAtRest, aim.rotationOffset),
            ScaleConstraint s => (s.scalingAxis, s.scaleAtRest, s.scaleOffset),
            _ => throw new InvalidDataException("Unexpected transform constraint.")
        };
        for (int i = 0; i < 22; i++)
        {
            string name = "Follow" + i;
            var source = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/{name}.fbx");
            using var stream = File.OpenRead(name + ".ulac");
            using var result = UnityScene.Export(ScenePackage.Read(stream));
            var root = result.Roots.Single();
            var left = source.GetComponentsInChildren<IConstraint>(true);
            var right = root.GetComponentsInChildren<IConstraint>(true);
            if (left.Length != (i / 3 == 1 || i == 15 ? 0 : 1) || right.Length != left.Length)
                throw new InvalidDataException($"{name} constraint count {left.Length} != {right.Length}.");
            if (left.Length == 0) continue;
            var a = left.Single();
            var b = right.Single();
            var x = Values(a);
            var y = Values(b);
            if (a.GetType() != b.GetType() || ((Component)a).name != ((Component)b).name ||
                a.constraintActive != b.constraintActive || a.locked != b.locked ||
                Mathf.Abs(a.weight - b.weight) > Tolerance || x.axes != y.axes ||
                Vector3.Distance(x.rest, y.rest) > (a is RotationConstraint or AimConstraint ? .001f : Tolerance) || Vector3.Distance(x.offset, y.offset) > Tolerance ||
                a.sourceCount != 2 || a.sourceCount != b.sourceCount)
                throw new InvalidDataException($"{name} constraint differs {x} vs {y}, rest error {Vector3.Distance(x.rest, y.rest)}, weight {a.weight}/{b.weight}, active {a.constraintActive}/{b.constraintActive}, sources {a.sourceCount}/{b.sourceCount}.");
            if (a is ParentConstraint pa && b is ParentConstraint pb)
            {
                if (pa.rotationAxis != pb.rotationAxis || Vector3.Distance(pa.rotationAtRest, pb.rotationAtRest) > .001f)
                    throw new InvalidDataException($"{name} parent rotation differs.");
                for (int j = 0; j < pa.sourceCount; j++)
                    if (Vector3.Distance(pa.GetTranslationOffset(j), pb.GetTranslationOffset(j)) > Tolerance ||
                        Vector3.Distance(pa.GetRotationOffset(j), pb.GetRotationOffset(j)) > Tolerance)
                        throw new InvalidDataException($"{name} parent offset {j} differs.");
            }
            if (a is AimConstraint aa && b is AimConstraint ab &&
                (aa.aimVector != ab.aimVector || aa.upVector != ab.upVector || aa.worldUpVector != ab.worldUpVector ||
                 aa.worldUpType != ab.worldUpType || (aa.worldUpObject ? root.transform : null) != ab.worldUpObject))
                throw new InvalidDataException($"{name} aim differs {aa.worldUpType}/{ab.worldUpType}.");
            for (int j = 0; j < a.sourceCount; j++)
                if (a.GetSource(j).sourceTransform.name != b.GetSource(j).sourceTransform.name ||
                    Mathf.Abs(a.GetSource(j).weight - b.GetSource(j).weight) > Tolerance)
                    throw new InvalidDataException($"{name} constraint source {j} differs.");
        }
        Debug.Log("TRANSFORM_CONSTRAINTS_OK");
    }

    private static void VerifyLookAt()
    {
        for (int i = 0; i < 9; i++)
        {
            string name = "Aimed" + i;
            var source = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/{name}.fbx");
            using var stream = File.OpenRead(name + ".ulac");
            using var result = UnityScene.Export(ScenePackage.Read(stream));
            var root = result.Roots.Single();
            var constraints = source.GetComponentsInChildren<LookAtConstraint>(true);
            if (constraints.Length != (i == 0 || i >= 4 ? 5 : 0) ||
                constraints.Length != root.GetComponentsInChildren<LookAtConstraint>(true).Length)
                throw new InvalidDataException($"Unexpected look-at count for {name}.");
            foreach (var a in constraints)
            {
                var b = root.transform.Find(a.name).GetComponent<LookAtConstraint>();
                if (!b || a.enabled != b.enabled || a.constraintActive != b.constraintActive ||
                    a.locked != b.locked || a.weight != b.weight || a.sourceCount != 1 || b.sourceCount != 1 ||
                    a.GetSource(0).weight != b.GetSource(0).weight ||
                    root.transform.Find(a.GetSource(0).sourceTransform.name) != b.GetSource(0).sourceTransform ||
                    a.useUpObject != b.useUpObject || a.roll != b.roll ||
                    (a.worldUpObject ? root.transform.Find(a.worldUpObject.name) : null) != b.worldUpObject ||
                    a.rotationAtRest != b.rotationAtRest || a.rotationOffset != b.rotationOffset ||
                    Quaternion.Angle(a.transform.localRotation, b.transform.localRotation) > .01f)
                    throw new InvalidDataException($"Look-at mismatch for {name}/{a.name}.");
            }
            if (i == 8)
            {
                var clip = AssetDatabase.LoadAllAssetsAtPath($"Assets/{name}.fbx").OfType<AnimationClip>()
                    .Single(c => !c.name.StartsWith("__preview__"));
                var clone = UnityEngine.Object.Instantiate(source);
                try
                {
                    foreach (float time in new[] { 0f, .25f, .5f, .75f, 1f })
                    {
                        clip.SampleAnimation(clone, time);
                        result.SampleAnimation(result.Animations.Single(), time);
                        var a = clone.transform.Find("Cam1").GetComponent<LookAtConstraint>();
                        var b = root.transform.Find("Cam1").GetComponent<LookAtConstraint>();
                        if (Vector3.Distance(a.GetSource(0).sourceTransform.position,
                                b.GetSource(0).sourceTransform.position) > Tolerance ||
                            Vector3.Distance(a.worldUpObject.position, b.worldUpObject.position) > Tolerance)
                            throw new InvalidDataException($"Moving look-at reference mismatch at {time}.");
                    }
                }
                finally { UnityEngine.Object.DestroyImmediate(clone); }
            }
        }
        Debug.Log("LOOK_AT_OK");
    }

    private static void VerifyCameras(string name)
    {
        var source = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/{name}.fbx");
        using var stream = File.OpenRead(name + ".ulac");
        using var result = UnityScene.Export(ScenePackage.Read(stream));
        var root = result.Roots.Single();
        var cameras = source.GetComponentsInChildren<Camera>(true);
        if (cameras.Length != 5 || root.GetComponentsInChildren<Camera>(true).Length != cameras.Length)
            throw new InvalidDataException("Expected five imported cameras.");
        foreach (var a in cameras)
        {
            var b = root.transform.Find(a.name).GetComponent<Camera>();
            if (!b || a.enabled != b.enabled || a.orthographic != b.orthographic ||
                a.usePhysicalProperties != b.usePhysicalProperties || a.gateFit != b.gateFit)
                throw new InvalidDataException($"Camera mode mismatch at {name}/{a.name}.");
            void Compare(float x, float y, string field, float limit = Tolerance)
            {
                if (NumericChecks.Differs(Mathf.Abs(x - y), limit))
                    throw new InvalidDataException($"{name}/{a.name} {field} expected {x}, got {y}.");
            }
            Compare(Quaternion.Angle(a.transform.localRotation, b.transform.localRotation), 0, "rotation", .01f);
            Compare(a.nearClipPlane, b.nearClipPlane, "near");
            Compare(a.farClipPlane, b.farClipPlane, "far");
            Compare(a.orthographicSize, b.orthographicSize, "size");
            Compare(a.fieldOfView, b.fieldOfView, "FOV");
            Compare(a.focalLength, b.focalLength, "focal length");
            Compare(a.focusDistance, b.focusDistance, "focus distance");
            Compare(Vector2.Distance(a.sensorSize, b.sensorSize), 0, "sensor");
            Compare(Vector2.Distance(a.lensShift, b.lensShift), 0, "shift");
        }
        NumericChecks.Report(name);
        Debug.Log($"CAMERAS_OK {name}");
    }

    private static void VerifyAttributes()
    {
        var source = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/AttrPairs.fbx");
        using var input = File.OpenRead("AttrPairs.ulac");
        using var copy = UnityScene.Export(ScenePackage.Read(input));
        var root = copy.Roots.Single();
        for (int i = 0; i < 22; i++)
        {
            var name = $"Node{i:00}";
            var a = source.transform.Find(name);
            var b = root.transform.Find(name);
            if (!a || !b || Quaternion.Angle(a.localRotation, b.localRotation) > .01f ||
                (bool)a.GetComponent<MeshRenderer>() != (bool)b.GetComponent<MeshRenderer>())
                throw new InvalidDataException($"Unexpected transform or mesh at {name}.");
            var light = a.GetComponents<Light>().SingleOrDefault();
            var restoredLight = b.GetComponents<Light>().SingleOrDefault();
            var camera = a.GetComponents<Camera>().SingleOrDefault();
            var restoredCamera = b.GetComponents<Camera>().SingleOrDefault();
            if ((bool)light != (bool)restoredLight || (bool)camera != (bool)restoredCamera ||
                (light && (light.type != restoredLight.type || Mathf.Abs(light.intensity - restoredLight.intensity) > Tolerance)) ||
                (camera && Mathf.Abs(camera.focalLength - restoredCamera.focalLength) > Tolerance))
                throw new InvalidDataException($"Unexpected default attribute at {name}.");
        }
        foreach (string prefix in new[] { "MeshPair", "SkinPair" })
        for (int reverse = 0; reverse <= 1; reverse++)
        for (int selection = 0; selection <= 3; selection++)
        {
            string name = $"{prefix}{reverse}{selection}";
            string path = $"Assets/{name}.fbx";
            var original = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            using var stream = File.OpenRead(name + ".ulac");
            var scene = ScenePackage.Read(stream);
            using var result = UnityScene.Export(scene);
            var restored = result.Roots.Single();
            var renderer = original.GetComponentsInChildren<Renderer>().Single();
            if (scene.Meshes.Count != 1 || renderer.GetType() != restored.GetComponentsInChildren<Renderer>().Single().GetType())
                throw new InvalidDataException($"Wrong mesh selection in {name}.");
            if (renderer is SkinnedMeshRenderer)
                Compare(Observe(original, path), Observe(restored, path));
            else
                TriangleFixture.Compare(name, original, restored, material => material.color);
            if (prefix == "MeshPair")
            {
                using var other = File.OpenRead(name + ".assimp.ulac");
                using var assimp = UnityScene.Export(ScenePackage.Read(other));
                TriangleFixture.Compare(name + ".assimp", original, assimp.Roots.Single(), material => material.color);
            }
        }
        // Assimp splits one FBX geometry by material. Keep both submeshes.
        using var multiInput = File.OpenRead("Multi.assimp.ulac");
        using var multi = UnityScene.Export(ScenePackage.Read(multiInput));
        TriangleFixture.Compare("Multi", AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Multi.fbx"),
            multi.Roots.Single(), material => material.color);
        Debug.Log("ATTRIBUTES_OK");
    }

    private static void VerifyLights(string name)
    {
        var source = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/{name}.fbx");
        using var stream = File.OpenRead(name + ".ulac");
        using var result = UnityScene.Export(ScenePackage.Read(stream));
        var root = result.Roots.Single();
        var lights = source.GetComponentsInChildren<Light>(true);
        var unbound = root.transform.Find("Lamp5");
        if (!unbound || unbound.GetComponent<Light>() || source.transform.Find("Lamp5").GetComponent<Light>() ||
            NumericChecks.Differs(Quaternion.Angle(unbound.localRotation, source.transform.Find("Lamp5").localRotation), .01f))
            throw new InvalidDataException("Unexpected light without DefaultAttributeIndex.");
        if (lights.Length != 5 || root.GetComponentsInChildren<Light>(true).Length != lights.Length)
            throw new InvalidDataException("Expected five imported lights.");
        foreach (var a in lights)
        {
            var b = root.transform.Find(a.name).GetComponent<Light>();
            if (!b || a.type != b.type || a.enabled != b.enabled || a.shadows != b.shadows ||
                NumericChecks.Differs(Quaternion.Angle(a.transform.localRotation, b.transform.localRotation), .01f) ||
                NumericChecks.Differs(Vector4.Distance(a.color, b.color), Tolerance) ||
                NumericChecks.Differs(Mathf.Abs(a.intensity - b.intensity), Tolerance) ||
                NumericChecks.Differs(Mathf.Abs(a.range - b.range), Tolerance) ||
                NumericChecks.Differs(Mathf.Abs(a.spotAngle - b.spotAngle), Tolerance) ||
                NumericChecks.Differs(Mathf.Abs(a.innerSpotAngle - b.innerSpotAngle), Tolerance))
                throw new InvalidDataException($"Light mismatch at {a.name}.");
        }
        NumericChecks.Report("lights");
        Debug.Log("LIGHTS_OK");
    }

    private static void VerifyOptimizedRigs()
    {
        for (int rig = 0; rig < 5; rig++)
        for (int variant = 0; variant < 5; variant++)
        {
            string name = $"Optimized{rig}{variant}";
            string path = "Assets/" + name + ".fbx";
            var original = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var importer = (ModelImporter)AssetImporter.GetAtPath(path);
            using var input = File.OpenRead(name + ".ulac");
            var scene = ScenePackage.Read(input);
            var paths = scene.Roots.Single().OptimizedHierarchyPaths;
            if (paths == null || !paths.SequenceEqual(importer.extraExposedTransformPaths))
                throw new InvalidDataException(name + " exposed transform paths");
            using var full = UnityScene.ExportExpanded(scene);
            if (full.IdMap.Count != scene.Nodes.Count || !full.Roots.Single().GetComponent<Animator>().hasTransformHierarchy)
                throw new InvalidDataException(name + " expanded hierarchy");
            using var result = UnityScene.Export(scene);
            var copy = result.Roots.Single();
            var expected = original.GetComponent<Animator>();
            var actual = copy.GetComponent<Animator>();
            if (expected.hasTransformHierarchy || actual.hasTransformHierarchy || actual.isHuman != expected.isHuman)
                throw new InvalidDataException(name + " optimized Animator");
            Dictionary<string, Transform> Hierarchy(GameObject root) =>
                root.GetComponentsInChildren<Transform>(true).ToDictionary(t => AnimationUtility.CalculateTransformPath(t, root.transform));
            var expanded = UnityEngine.Object.Instantiate(original);
            try
            {
                AnimatorUtility.DeoptimizeTransformHierarchy(expanded);
                var hierarchy = Hierarchy(expanded);
                if (!hierarchy.Keys.ToHashSet().SetEquals(Hierarchy(full.Roots.Single()).Keys))
                    throw new InvalidDataException(name + " expanded bone paths");
                if (rig < 2)
                {
                    var renderer = expanded.GetComponentInChildren<SkinnedMeshRenderer>(true);
                    var node = scene.Nodes.Single(n => n.Deformation != null);
                    var originalBones = node.Deformation.Bones.Select(b => b.NodeId).ToHashSet();
                    node.MeshId = UnityScene.CaptureMesh(scene, "captured", renderer.sharedMesh).Id;
                    UnityScene.CaptureDeformation(node, renderer, t => scene.Nodes.Single(n => n.Name == t.name).Id);
                    if (!originalBones.SetEquals(node.Deformation.Bones.Select(b => b.NodeId)))
                        throw new InvalidDataException(name + " expanded skin bindings");
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(expanded); }
            var left = Hierarchy(original);
            var right = Hierarchy(copy);
            var exposed = left.Keys.ToHashSet();
            // Explicit skin bindings remain available on runtime-built meshes.
            if (rig < 2) exposed.UnionWith(new[] { "Arm", "Tip" });
            if (!exposed.SetEquals(right.Keys) || !right.Values.Select(t => t.gameObject).ToHashSet().SetEquals(result.IdMap.Values))
                throw new InvalidDataException(name + " exposed objects " + string.Join(",", left.Keys) + " vs " + string.Join(",", right.Keys));
            foreach (var pair in left)
            {
                var t = right[pair.Key];
                CheckVector(pair.Value.localPosition, t.localPosition, name + " " + pair.Key + " position");
                CheckVector(pair.Value.localScale, t.localScale, name + " " + pair.Key + " scale");
                if (Quaternion.Angle(pair.Value.localRotation, t.localRotation) > .05f)
                    throw new InvalidDataException(name + " rotation " + pair.Key);
            }
            var skin = original.GetComponentInChildren<SkinnedMeshRenderer>(true);
            var restored = copy.GetComponentInChildren<SkinnedMeshRenderer>(true);
            if ((bool)skin != (bool)restored || rig < 2 && (restored.bones.Length != 2 || restored.bones.Any(t => !t)))
                throw new InvalidDataException(name + " optimized skeleton");
            if (actual.isHuman && paths.Count != 0)
            {
                var human = UnityEngine.Object.Instantiate(original);
                var motion = AssetDatabase.LoadAllAssetsAtPath("Assets/Wave.fbx").OfType<AnimationClip>()
                    .Single(c => !c.name.StartsWith("__preview__", StringComparison.Ordinal));
                var poseGraph = PlayableGraph.Create();
                try
                {
                    var players = new List<AnimationClipPlayable>();
                    foreach (var animator in new[] { human.GetComponent<Animator>(), actual })
                    {
                        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                        var player = AnimationClipPlayable.Create(poseGraph, motion);
                        players.Add(player);
                        AnimationPlayableOutput.Create(poseGraph, animator.name, animator).SetSourcePlayable(player);
                    }
                    poseGraph.Play();
                    var bones = Hierarchy(human);
                    var initial = bones.ToDictionary(pair => pair.Key, pair => pair.Value.rotation);
                    foreach (double time in new[] { 0, .5, 1 })
                    {
                        foreach (var player in players) player.SetTime(time);
                        poseGraph.Evaluate(0);
                        foreach (var pair in bones)
                        {
                            var target = right[pair.Key];
                            CheckVector(pair.Value.position, target.position, name + " posed " + pair.Key);
                            CheckBoneRotation(pair.Value.rotation, target.rotation, name + " posed " + pair.Key);
                        }
                    }
                    if (bones.TryGetValue("Chest", out var chest) && Quaternion.Angle(initial["Chest"], chest.rotation) < .05f)
                        throw new InvalidDataException(name + " exposed chest did not rotate");
                }
                finally
                {
                    poseGraph.Destroy();
                    UnityEngine.Object.DestroyImmediate(human);
                }
            }
            if (rig > 1) continue;
            var clip = AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>().Single(c => c.name == "Motion");
            Unilacrum.Editor.AnimationCurveImporter.Attach(scene, 0, clip);
            using var bytes = new MemoryStream();
            ScenePackage.Write(bytes, scene);
            bytes.Position = 0;
            var saved = ScenePackage.Read(bytes);
            using var captured = UnityScene.Export(saved);
            var rebuilt = Unilacrum.Editor.AnimationClipExporter.Create(saved.Animations.Single());
            var instance = UnityEngine.Object.Instantiate(original);
            var graph = PlayableGraph.Create();
            var a = new Mesh();
            var b = new Mesh();
            try
            {
                var source = instance.GetComponentInChildren<SkinnedMeshRenderer>();
                var map = source.sharedMesh.vertices.Select(v => Array.FindIndex(restored.sharedMesh.vertices, w => w == v)).ToArray();
                var roundTrip = captured.Roots.Single().GetComponent<Animator>();
                var capturedSkin = roundTrip.GetComponentInChildren<SkinnedMeshRenderer>();
                var playables = new List<AnimationClipPlayable>();
                foreach (var animator in new[] { instance.GetComponent<Animator>(), actual, roundTrip })
                {
                    animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    var playable = AnimationClipPlayable.Create(graph, animator == roundTrip ? rebuilt : clip);
                    playables.Add(playable);
                    AnimationPlayableOutput.Create(graph, animator.name, animator).SetSourcePlayable(playable);
                }
                graph.Play();
                Vector3[] start = null;
                foreach (double time in new[] { 0, .25, .6, 1 })
                {
                    foreach (var playable in playables) playable.SetTime(time);
                    graph.Evaluate(0);
                    source.BakeMesh(a);
                    restored.BakeMesh(b);
                    for (int k = 0; k < map.Length; k++)
                        CheckVector(source.transform.TransformPoint(a.vertices[k]), restored.transform.TransformPoint(b.vertices[map[k]]), name + " optimized vertex " + k + " at " + time);
                    capturedSkin.BakeMesh(b);
                    for (int k = 0; k < map.Length; k++)
                        CheckVector(source.transform.TransformPoint(a.vertices[k]), capturedSkin.transform.TransformPoint(b.vertices[k]),
                            name + " captured vertex " + k + " at " + time);
                    if (start == null) start = a.vertices;
                    if (time == .6 && start.SequenceEqual(a.vertices))
                        throw new InvalidDataException(name + " animation did not deform the mesh");
                }
            }
            finally
            {
                graph.Destroy();
                UnityEngine.Object.DestroyImmediate(rebuilt);
                UnityEngine.Object.DestroyImmediate(a);
                UnityEngine.Object.DestroyImmediate(b);
                UnityEngine.Object.DestroyImmediate(instance);
            }
        }
        Debug.Log("OPTIMIZED_RIG_OK");
    }

    private static void VerifyMixedRigs()
    {
        for (int rig = 0; rig < 3; rig++)
        for (int variant = 0; variant < 5; variant++)
        {
            string name = $"MixedRig{rig}{variant}";
            var original = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/" + name + ".fbx");
            using var input = File.OpenRead(name + ".ulac");
            using var result = UnityScene.Export(ScenePackage.Read(input));
            var copy = result.Roots.Single();
            foreach (var root in new[] { original, copy })
                if (!root.GetComponentInChildren<SkinnedMeshRenderer>(true) ||
                    (bool)root.GetComponentInChildren<Light>(true) != (variant == 1) ||
                    (bool)root.GetComponentInChildren<Camera>(true) != (variant == 2))
                    throw new InvalidDataException(name + " unexpected renderer, light or camera");
            if (rig == 0)
            {
                var expected = original.GetComponent<Animation>();
                var actual = copy.GetComponent<Animation>();
                if (!actual || actual.cullingType != expected.cullingType)
                    throw new InvalidDataException(name + " Legacy culling mismatch");
                UnityEngine.Object.DestroyImmediate(actual);
                var attached = UnityScene.AttachLegacyAnimation(copy, new[] { expected.clip });
                if (attached.cullingType != expected.cullingType)
                    throw new InvalidDataException(name + " attached Legacy culling mismatch");
            }
            else
            {
                var expected = original.GetComponent<Animator>();
                var actual = copy.GetComponent<Animator>();
                if (!actual || !actual.avatar || !actual.avatar.isValid || actual.avatar.isHuman != (rig == 2) ||
                    actual.cullingMode != expected.cullingMode || actual.applyRootMotion != expected.applyRootMotion)
                    throw new InvalidDataException(name + " Animator settings mismatch");
            }
        }
        Debug.Log("MIXED_RIG_OK");
    }

    private static void VerifyAvatars()
    {
        foreach (string model in new[] { "Sample", "Deformed", "Animated", "VisibilityOnlyShape", "VisibilityOnlySkin" })
        for (int mode = 0; mode < 4; mode++)
        {
            string name = $"Generic{model}{mode}";
            string path = $"Assets/{name}.fbx";
            var source = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var avatar = AssetDatabase.LoadAssetAtPath<Avatar>(path);
            var animator = source.GetComponent<Animator>();
            using var input = File.OpenRead(name + ".ulac");
            var scene = ScenePackage.Read(input);
            var clips = AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>()
                .Where(c => !c.name.StartsWith("__preview__", StringComparison.Ordinal)).ToArray();
            var link = scene.Nodes.Single(n => n.ParentId == null).GenericAvatarSource;
            if (mode == 3)
            {
                var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                var expected = AssetDatabase.LoadAssetAtPath<Avatar>($"Assets/Generic{model}1.fbx");
                if (!expected || importer.sourceAvatar != expected ||
                    !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(expected, out string guid, out long id) ||
                    link == null || link.Guid != guid || link.FileId != id || link.Type != 3)
                    throw new InvalidDataException($"Incorrect external avatar source for {name}.");
            }
            else if (link != null) throw new InvalidDataException($"Unexpected avatar reference for {name}.");
            bool create = mode == 1 || mode == 2;
            if ((bool)avatar != create || (bool)animator != create || scene.Animations.Count != clips.Length)
                throw new InvalidDataException($"Unexpected Generic import for {name}.");
            if (name == "GenericDeformed2" && scene.Nodes.Single(n => n.ParentId == null).GenericAvatar?.RootMotionTransform != "Arm")
                throw new InvalidDataException("Missing generic root motion transform.");
            Avatar built = null;
            using (var copy = UnityScene.Export(scene))
            {
                var root = copy.Roots.Single();
                var actual = root.GetComponent<Animator>();
                if ((bool)actual != (bool)animator || root.GetComponentsInChildren<Animator>(true).Length != (avatar ? 1 : 0))
                    throw new InvalidDataException($"Animator mismatch for {name}.");
                if (!avatar) continue;
                built = actual.avatar;
                if (animator.avatar != avatar || !built || !built.isValid || built.isHuman ||
                    built.name != avatar.name || built.isValid != avatar.isValid || avatar.isHuman ||
                    actual.enabled != animator.enabled || actual.applyRootMotion != animator.applyRootMotion ||
                    actual.runtimeAnimatorController || actual.cullingMode != animator.cullingMode)
                    throw new InvalidDataException($"Generic avatar mismatch for {name}, applyRootMotion={animator.applyRootMotion} vs {actual.applyRootMotion}, culling={animator.cullingMode} vs {actual.cullingMode}.");
            }
            if (built || !avatar) throw new InvalidDataException($"Avatar ownership mismatch for {name}.");
        }
        Debug.Log("AVATARS_OK");
    }

    private static void CheckBoneRotation(Quaternion expected, Quaternion actual, string label)
    {
        // q and -q represent the same rotation. Compare chord length directly
        // so tiny angular deviations are not hidden by a rounded unit dot.
        var a = new Vector4(expected.x, expected.y, expected.z, expected.w);
        var b = new Vector4(actual.x, actual.y, actual.z, actual.w);
        CheckNumber(0, Mathf.Min((a - b).magnitude, (a + b).magnitude), label);
    }

    private static void VerifyHumanoidSource(string model)
    {
        var path = $"Assets/{model}.fbx";
        var importer = (ModelImporter)AssetImporter.GetAtPath(path);
        var source = AssetDatabase.LoadAssetAtPath<Avatar>("Assets/Human.fbx");
        using var input = File.OpenRead(model + ".ulac");
        var scene = ScenePackage.Read(input);
        var root = scene.Nodes.Single(n => n.ParentId == null);
        var link = root.HumanoidAvatarSource;
        if (!source || !source.isHuman || importer.sourceAvatar != source ||
            !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(source, out string guid, out long id) ||
            link == null || link.Guid != guid || link.FileId != id || link.Type != 3 ||
            root.HumanoidAvatar != null || root.GenericAvatarSource != null)
            throw new InvalidDataException($"Incorrect humanoid source for {model}.");
        using var copy = UnityScene.Export(scene);
        if (AssetDatabase.LoadAssetAtPath<Avatar>(path) ||
            AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponentInChildren<Animator>(true) ||
            copy.Roots.Single().GetComponentInChildren<Animator>(true))
            throw new InvalidDataException($"Unexpected local avatar or animator for {model}.");
        var snapshot = root.CopiedHumanDescription;
        var expected = importer.humanDescription;
        if (snapshot == null || snapshot.Human.Count != expected.human.Length || snapshot.Human.Count != 21 ||
            snapshot.Skeleton.Count != expected.skeleton.Length || snapshot.TranslationDoF != expected.hasTranslationDoF)
            throw new InvalidDataException("Copied description differs.");
        CheckNumber(expected.upperArmTwist, snapshot.ArmTwist, "copied arm twist");
        CheckNumber(expected.lowerArmTwist, snapshot.ForeArmTwist, "copied forearm twist");
        CheckNumber(expected.upperLegTwist, snapshot.UpperLegTwist, "copied upper leg twist");
        CheckNumber(expected.lowerLegTwist, snapshot.LegTwist, "copied leg twist");
        CheckNumber(expected.armStretch, snapshot.ArmStretch, "copied arm stretch");
        CheckNumber(expected.legStretch, snapshot.LegStretch, "copied leg stretch");
        CheckNumber(expected.feetSpacing, snapshot.FeetSpacing, "copied feet spacing");
        foreach (var b in expected.human)
        {
            var other = snapshot.Human.Single(h => h.HumanName == b.humanName);
            if (other.BoneName != b.boneName || other.UseDefaultValues != b.limit.useDefaultValues)
                throw new InvalidDataException($"Copied mapping differs for {b.humanName}.");
            if (!other.UseDefaultValues)
            {
                CheckVector(b.limit.min, new Vector3(other.Min.X, other.Min.Y, other.Min.Z), "copied min");
                CheckVector(b.limit.max, new Vector3(other.Max.X, other.Max.Y, other.Max.Z), "copied max");
                CheckVector(b.limit.center, new Vector3(other.Center.X, other.Center.Y, other.Center.Z), "copied center");
                CheckNumber(b.limit.axisLength, other.AxisLength, "copied length");
            }
        }
        foreach (var b in expected.skeleton)
        {
            var other = snapshot.Skeleton.Single(t => t.Name == b.name);
            var q = other.Rotation;
            CheckVector(b.position, new Vector3(other.Position.X, other.Position.Y, other.Position.Z), b.name);
            CheckVector(b.scale, new Vector3(other.Scale.X, other.Scale.Y, other.Scale.Z), b.name);
            CheckBoneRotation(b.rotation, new Quaternion(q.X, q.Y, q.Z, q.W), b.name);
        }
        NumericChecks.Report("humanoid-source");
    }

    private static void VerifyHumanoid(string model)
    {
        string path = $"Assets/{model}.fbx";
        var original = AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponent<Animator>();
        using var input = File.OpenRead(model + ".ulac");
        var scene = ScenePackage.Read(input);
        using var copy = UnityScene.Export(scene);
        var actual = copy.Roots.Single().GetComponent<Animator>();
        if (!original || !original.avatar || !original.avatar.isHuman || !original.avatar.isValid ||
            !actual || !actual.avatar || !actual.avatar.isHuman || !actual.avatar.isValid ||
            actual.avatar.name != original.avatar.name || actual.applyRootMotion != original.applyRootMotion ||
            actual.cullingMode != original.cullingMode)
            throw new InvalidDataException("Humanoid animator mismatch.");
        var imported = actual.GetComponentsInChildren<Transform>(true).ToDictionary(t => t.name);
        foreach (var t in original.GetComponentsInChildren<Transform>(true))
        {
            var other = imported[t.name];
            CheckVector(t.localPosition, other.localPosition, t.name + " imported position");
            CheckBoneRotation(t.localRotation, other.localRotation, t.name + " imported rotation");
            CheckVector(t.localScale, other.localScale, t.name + " imported scale");
        }
        var expected = original.avatar.humanDescription;
        var restored = actual.avatar.humanDescription;
        CheckNumber(original.humanScale, actual.humanScale, "human scale");
        CheckNumber(expected.upperArmTwist, restored.upperArmTwist, "upper arm twist");
        CheckNumber(expected.lowerArmTwist, restored.lowerArmTwist, "lower arm twist");
        CheckNumber(expected.upperLegTwist, restored.upperLegTwist, "upper leg twist");
        CheckNumber(expected.lowerLegTwist, restored.lowerLegTwist, "lower leg twist");
        CheckNumber(expected.armStretch, restored.armStretch, "arm stretch");
        CheckNumber(expected.legStretch, restored.legStretch, "leg stretch");
        CheckNumber(expected.feetSpacing, restored.feetSpacing, "feet spacing");
        if (expected.hasTranslationDoF != restored.hasTranslationDoF || expected.human.Length != restored.human.Length ||
            expected.skeleton.Length != restored.skeleton.Length)
            throw new InvalidDataException($"Humanoid count mismatch {expected.human.Length}/{restored.human.Length} {expected.skeleton.Length}/{restored.skeleton.Length}.");
        if (((model == "FingerHuman" || model == "JointHuman" || model == "CurlHuman") && expected.human.Length != 50) ||
            (model == "PartialHuman" && expected.human.Length != 30))
            throw new InvalidDataException($"Unexpected finger mapping on {model}.");
        foreach (var b in expected.human)
        {
            var other = restored.human.Single(h => h.humanName == b.humanName);
            if (other.boneName != b.boneName || other.limit.useDefaultValues != b.limit.useDefaultValues)
                throw new InvalidDataException($"Humanoid mapping mismatch for {b.humanName}.");
            if (!b.limit.useDefaultValues)
            {
                CheckVector(b.limit.min, other.limit.min, "limit min");
                CheckVector(b.limit.max, other.limit.max, "limit max");
                CheckVector(b.limit.center, other.limit.center, "limit center");
                CheckNumber(b.limit.axisLength, other.limit.axisLength, "limit axis");
            }
        }
        foreach (var b in expected.skeleton)
        {
            string boneName = b.name == model + "(Clone)" ? model : b.name;
            var other = restored.skeleton.Single(t => t.name == boneName);
            CheckVector(b.position, other.position, b.name + " position");
            CheckVector(b.scale, other.scale, b.name + " scale");
            CheckBoneRotation(b.rotation, other.rotation, b.name + " rotation");
        }
        if (model == "Human" && (expected.human.Length != 21 || expected.skeleton.Length != 23 ||
            expected.human.Single(h => h.humanName == "Neck").limit.useDefaultValues))
            throw new InvalidDataException("Expected explicit humanoid mapping and custom neck limits.");
        var instance = UnityEngine.Object.Instantiate(original.gameObject);
        try
        {
            using var referencePose = new HumanPoseHandler(original.avatar, instance.transform);
            using var restoredPose = new HumanPoseHandler(actual.avatar, actual.transform);
            var pose = new HumanPose { bodyRotation = Quaternion.identity, muscles = new float[HumanTrait.MuscleCount] };
            for (int i = 0; i < pose.muscles.Length; i++) pose.muscles[i] = .2f * Mathf.Sin(i);
            referencePose.SetHumanPose(ref pose);
            restoredPose.SetHumanPose(ref pose);
            var transforms = actual.GetComponentsInChildren<Transform>(true).ToDictionary(t => t.name);
            foreach (var t in instance.GetComponentsInChildren<Transform>(true))
            {
                if (t == instance.transform) continue;
                var other = transforms[t.name];
                CheckVector(t.position, other.position, t.name + " posed position");
                CheckBoneRotation(t.rotation, other.rotation, t.name + " posed rotation");
            }
        }
        finally { UnityEngine.Object.DestroyImmediate(instance); }
        NumericChecks.Report("humanoid-" + model);
        Debug.Log("HUMANOID_OK");
    }

    private static void VerifyCurveWeights()
    {
        var keys = new[] {
            new Keyframe(0, -1, 0, 2, 0, .12f) { weightedMode = WeightedMode.Out },
            new Keyframe(.7f, .5f, -1, 3, .55f, .25f) { weightedMode = WeightedMode.Both },
            new Keyframe(1, 1, 0, 0)
        };
        var reference = new AnimationCurve(keys) { preWrapMode = WrapMode.PingPong, postWrapMode = WrapMode.Loop };
        var curve = new AnimatorCurve("test", keys.Select(k => new AnimatorKey(k.time, k.value, k.inTangent,
            k.outTangent, 0, (CurveWeights)k.weightedMode, k.inWeight, k.outWeight)), CurveWrap.PingPong, CurveWrap.Loop);
        for (int i = -120; i <= 240; i++)
        {
            float time = (i + .25f) / 120;
            CheckNumber(reference.Evaluate(time), curve.Evaluate(time), "weighted curve " + time);
        }
        NumericChecks.Report("weighted-evaluation");
    }

    private static void VerifyHumanPlayback()
    {
        float maxRoot = 0, maxHips = 0;
        foreach (var model in new[] { "HumanTravel", "HumanLoop", "HumanTurn", "HumanMirror", "Stride", "Wave" })
        {
            string path = "Assets/" + model + ".fbx";
            var clip = AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>()
                .Single(c => !c.name.StartsWith("__preview__", StringComparison.Ordinal));
            var rig = AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponent<Animator>();
            var scene = new SceneDocument();
            scene.AddNode("rig", "Rig");
            var playback = Unilacrum.Editor.HumanMotionImporter.ImportPlayback(clip, rig);
            if (model == "HumanLoop" || model == "HumanTurn" || model == "HumanMirror")
            {
                if (clip.events.Length != 2) throw new InvalidDataException("Missing Humanoid events.");
                AnimatedProbe.VerifyEditorEvents(clip, playback, Unilacrum.Editor.HumanMotionImporter.Import(clip));
            }
            scene.AddAnimation(playback);
            using var bytes = new MemoryStream();
            ScenePackage.Write(bytes, scene);
            bytes.Position = 0;
            var saved = ScenePackage.Read(bytes).Animations.Single();
            if (saved.LoopTime != (model == "HumanLoop" || model == "HumanTurn" || model == "HumanMirror") || saved.HumanMotion.RootMotion.Count != 31 ||
                (model == "HumanTurn" && Math.Abs(saved.SampleHumanRoot(1).Rotation.Y) < .5f) ||
                (model.StartsWith("Human") && saved.SampleHumanRoot(1).Position.Length() < 1))
                throw new InvalidDataException("Missing Humanoid displacement or loop flag.");
            foreach (var targetName in new[] { "AutoHuman", "TallHuman" })
            {
                using var input = File.OpenRead(targetName + ".ulac");
                var document = ScenePackage.Read(input);
                using var result = UnityScene.Export(document);
                var target = result.Roots.Single().GetComponent<Animator>();
                var origin = new Pose(target.transform.position, target.transform.rotation);
                var source = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/" + targetName + ".fbx"));
                var graph = PlayableGraph.Create();
                try
                {
                    var animator = source.GetComponent<Animator>();
                    animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    animator.applyRootMotion = true;
                    animator.fireEvents = false;
                    var playable = AnimationClipPlayable.Create(graph, clip);
                    AnimationPlayableOutput.Create(graph, "Test", animator).SetSourcePlayable(playable);
                    graph.Play();
                    foreach (double time in new[] { 0, .2, .417, .5, .9, 1, 1.5, -.5, 2.5, .3, 0 })
                    {
                        playable.SetTime(time);
                        graph.Evaluate(0);
                        HumanMotion.ApplyPlayback(result, document.Roots.Single().Id, saved, time, origin);
                        string label = model + "/" + targetName + " " + time;
                        maxRoot = Mathf.Max(maxRoot, Vector3.Distance(source.transform.position, target.transform.position));
                        CheckVector(source.transform.position, target.transform.position, label + " root position");
                        CheckBoneRotation(source.transform.rotation, target.transform.rotation, label + " root rotation");
                        var a = animator.GetBoneTransform(HumanBodyBones.Hips);
                        var b = target.GetBoneTransform(HumanBodyBones.Hips);
                        // Retargeting the sampled muscles can shift the pelvis slightly with different proportions.
                        float limit = targetName == "AutoHuman" ? Tolerance : .003f;
                        maxHips = Mathf.Max(maxHips, Vector3.Distance(a.position, b.position));
                        if (Vector3.Distance(a.position, b.position) > limit)
                            throw new InvalidDataException($"{label} hips differ by {Vector3.Distance(a.position, b.position)}.");
                        CheckBoneRotation(a.rotation, b.rotation, label + " hips rotation");
                    }
                }
                finally
                {
                    graph.Destroy();
                    UnityEngine.Object.DestroyImmediate(source);
                }
            }
        }
        Debug.Log($"HUMAN_PLAYBACK_OK maxRoot={maxRoot} maxHips={maxHips}");
    }

    private static void VerifyMaskedWave()
    {
        var rig = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/MaskedWave.fbx").GetComponent<Animator>();
        var clips = AssetDatabase.LoadAllAssetsAtPath("Assets/MaskedWave.fbx").OfType<AnimationClip>()
            .Where(c => c.name.StartsWith("Part", StringComparison.Ordinal)).ToDictionary(c => c.name);
        var scene = new SceneDocument();
        scene.AddNode("rig", "Rig");
        for (int i = 0; i <= 13; i++)
            scene.AddAnimation(Unilacrum.Editor.HumanMotionImporter.Import(clips["Part" + i]));
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        var copy = ScenePackage.Read(bytes);
        for (int i = 0; i <= 13; i++)
        {
            var animation = copy.Animations[i];
            var clip = clips["Part" + i];
            var channels = AnimationUtility.GetCurveBindings(clip).Where(b => b.type == typeof(Animator))
                .ToDictionary(b => b.propertyName, b => AnimationUtility.GetEditorCurve(clip, b));
            var motion = animation.HumanMotion;
            if (animation.Mask == null || animation.Mask.Body.Where((enabled, part) => enabled != (part != i)).Any() ||
                !channels.Keys.OrderBy(n => n).SequenceEqual(motion.SourceCurves.Select(c => c.Name).OrderBy(n => n)))
                throw new InvalidDataException("Changed masked channels in " + clip.name);
            var rebuilt = Unilacrum.Editor.AnimationClipExporter.Create(animation);
            try
            {
                var bindings = AnimationUtility.GetCurveBindings(rebuilt);
                if (!channels.Keys.OrderBy(n => n).SequenceEqual(bindings.Select(b => b.propertyName).OrderBy(n => n)))
                    throw new InvalidDataException("Changed rebuilt bindings in " + clip.name);
                AnimatedProbe.VerifyHumanPlayback(clip, rebuilt, rig);
            }
            finally { UnityEngine.Object.DestroyImmediate(rebuilt); }
            foreach (float t in new[] { .17f, .485f, .92f })
            {
                var pose = animation.SampleHumanPose(t);
                float Value(string name, float fallback = 0) => channels.TryGetValue(name, out var c) ? c.Evaluate(t) : fallback;
                CheckNumber(Value("RootT.y"), pose.BodyPosition.Y, clip.name + " body");
                CheckNumber(Value("RootQ.w", 1), pose.BodyRotation.W, clip.name + " rotation");
                for (int j = 0; j < motion.MuscleNames.Count; j++)
                    CheckNumber(Value(SceneHumanMotion.MuscleBinding(motion.MuscleNames[j])), pose.Muscles[j], clip.name + " muscle");
                for (int j = 0; j < 4; j++)
                {
                    var goal = (HumanGoal)j;
                    CheckNumber(Value(goal + "T.x"), pose.GetGoal(goal).Position.X, clip.name + " goal");
                    CheckNumber(Value(goal + "Q.w", 1), pose.GetGoal(goal).Rotation.W, clip.name + " goal rotation");
                }
            }
        }
        Debug.Log("MASKED_WAVE_OK");
    }

    private static void VerifyReducedGrip()
    {
        const string path = "Assets/GripReduced.fbx";
        var importer = (ModelImporter)AssetImporter.GetAtPath(path);
        if (importer.animationCompression != ModelImporterAnimationCompression.KeyframeReduction)
            throw new InvalidDataException("Expected keyframe reduction.");
        var clip = AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>()
            .Single(c => !c.name.StartsWith("__preview__", StringComparison.Ordinal));
        var channels = AnimationUtility.GetCurveBindings(clip)
            .Where(b => b.type == typeof(Animator) && b.path == "")
            .ToDictionary(b => b.propertyName, b => AnimationUtility.GetEditorCurve(clip, b));
        var scene = new SceneDocument();
        scene.AddNode("rig", "Rig");
        if (Unilacrum.Editor.HumanMotionImporter.Import(clip, false).HumanMotion.SourceCurves.Count != 0)
            throw new InvalidDataException("Unexpected source curves.");
        var grid = new SceneAnimation("Resampled", 0, 1, 23.5, Array.Empty<TransformTrack>());
        scene.AddAnimation(grid);
        scene.SetHumanMotion(0, Unilacrum.Editor.HumanMotionImporter.Read(clip, grid));
        scene.AddAnimation(Unilacrum.Editor.HumanMotionImporter.Import(clip));
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        var saved = ScenePackage.Read(bytes);
        if (saved.Animations[0].SampleCount != 25 || saved.Animations[1].SampleCount != 31)
            throw new InvalidDataException("Unexpected Humanoid frame count.");
        foreach (var animation in saved.Animations)
        {
            var motion = animation.HumanMotion;
            if (motion.SourceCurves.Count != channels.Count)
                throw new InvalidDataException("Missing source curves.");
            foreach (var curve in motion.SourceCurves)
            {
                var original = channels[curve.Name];
                var restored = UnityScene.CreateAnimatorCurve(curve);
                if (original.length != curve.Keys.Count || original.preWrapMode != restored.preWrapMode ||
                    original.postWrapMode != restored.postWrapMode)
                    throw new InvalidDataException("Changed curve settings " + curve.Name);
                var keys = original.keys;
                for (int j = 0; j < keys.Length; j++)
                {
                    var k = keys[j];
                    var savedKey = curve.Keys[j];
                    int mode = savedKey.TangentMode;
                    if (k.time != savedKey.Time || k.value != savedKey.Value || k.inTangent != savedKey.InSlope ||
                        k.outTangent != savedKey.OutSlope || k.inWeight != savedKey.InWeight || k.outWeight != savedKey.OutWeight ||
                        (int)k.weightedMode != (int)savedKey.Weights || ((mode & 1) != 0) != AnimationUtility.GetKeyBroken(original, j) ||
                        ((mode >> 1) & 255) != (int)AnimationUtility.GetKeyLeftTangentMode(original, j) ||
                        (mode >> 9) != (int)AnimationUtility.GetKeyRightTangentMode(original, j))
                        throw new InvalidDataException("Changed key " + curve.Name);
                }
                for (int j = 0; j < 60; j++)
                {
                    float t = (j + .375f) / 60;
                    CheckNumber(original.Evaluate(t), curve.Evaluate(t), "portable " + curve.Name);
                    CheckNumber(original.Evaluate(t), restored.Evaluate(t), "restored " + curve.Name);
                }
            }
            for (int j = 0; j < 60; j++)
            {
                float t = (j + .375f) / 60;
                var sample = animation.SampleHumanPose(t);
                CheckNumber(channels["RootT.y"].Evaluate(t), sample.BodyPosition.Y, "subframe body");
                CheckNumber(channels["LeftHandT.x"].Evaluate(t), sample.GetGoal(HumanGoal.LeftHand).Position.X, "subframe IK");
                CheckNumber(channels["LeftHand.Index.1 Stretched"].Evaluate(t),
                    sample.Muscles[Array.IndexOf(HumanTrait.MuscleName, "Left Index 1 Stretched")], "subframe index");
            }
            NumericChecks.Report("source-curves-" + animation.Name);
            for (int i = 0; i < animation.SampleCount; i++)
            {
                float time = (float)Math.Min(i / animation.FrameRate, 1);
                var pose = motion.Samples[i];
                CheckNumber(channels["RootT.y"].Evaluate(time), pose.BodyPosition.Y, "reduced body");
                CheckNumber(channels["LeftHandT.x"].Evaluate(time), pose.GetGoal(HumanGoal.LeftHand).Position.X, "reduced hand");
                foreach (var key in new[] { "LeftHand.Index.1 Stretched", "LeftHand.Index.2 Stretched",
                    "RightHand.Ring.Spread", "RightHand.Thumb.3 Stretched" })
                {
                    string muscle = key.Replace("Hand.", " ").Replace(".", " ");
                    int index = Array.IndexOf(HumanTrait.MuscleName, muscle);
                    CheckNumber(channels[key].Evaluate(time), pose.Muscles[index], key);
                }
            }
            NumericChecks.Report("reduced-grip-" + animation.Name);
        }
        Debug.Log("REDUCED_GRIP_OK");
    }

    private static void VerifyHumanMotion(string model)
    {
        var clip = AssetDatabase.LoadAllAssetsAtPath($"Assets/{model}.fbx").OfType<AnimationClip>()
            .Single(c => !c.name.StartsWith("__preview__", StringComparison.Ordinal));
        var curves = AnimationUtility.GetCurveBindings(clip).Where(b => b.type == typeof(Animator) && b.path == "")
            .ToDictionary(b => b.propertyName, b => AnimationUtility.GetEditorCurve(clip, b));
        using var input = File.OpenRead(model + ".ulac");
        var scene = ScenePackage.Read(input);
        var animation = scene.Animations.Single();
        if (!clip.humanMotion || animation.Transforms.Count != 4 || animation.SampleCount != 31)
            throw new InvalidDataException("Missing animated Humanoid fixture.");
        // Keep the CLI conversion separate from the Unity capture below.
        var converted = animation.HumanMotion;
        if (converted == null || !converted.MuscleNames.SequenceEqual(HumanTrait.MuscleName))
            throw new InvalidDataException("Missing FBX muscle conversion " + model);
        using (var source = UnityScene.Export(scene))
        {
            var tracked = animation.Transforms.Select(t => source.IdMap[t.NodeId].transform).ToArray();
            var original = tracked.Select(t => t.localRotation).ToArray();
            var root = scene.Roots.Single().Id;
            var motion = HumanMotion.Capture(source, root, animation);
            if (model == "Wave")
            {
                if (HumanMotion.Capture(source, root, animation, includeGoals: false).Samples.Any(s => s.Goals.Count != 0))
                    throw new InvalidDataException("Unexpected IK goals.");
                var rig = source.Roots.Single().GetComponent<Animator>();
                foreach (HumanGoal goal in Enum.GetValues(typeof(HumanGoal)))
                {
                    float yaw = goal == HumanGoal.LeftHand ? -90 : goal == HumanGoal.RightHand ? 90 : 0;
                    var bone = rig.GetBoneTransform((HumanBodyBones)Enum.Parse(typeof(HumanBodyBones), goal.ToString()));
                    CheckBoneRotation(bone.rotation * Quaternion.AngleAxis(yaw, Vector3.up),
                        HumanMotion.GetIKGoal(motion.Samples[0], goal, rig.humanScale).rotation, "T-pose IK " + goal);
                }
            }
            scene.SetHumanMotion(0, motion);
            for (int i = 0; i < tracked.Length; i++)
                CheckBoneRotation(original[i], tracked[i].localRotation, "restored source pose");
        }
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        var saved = ScenePackage.Read(bytes).Animations.Single();
        var names = HumanTrait.MuscleName;
        foreach (var pair in curves.ToArray())
            if (pair.Key.StartsWith("LeftHand.") || pair.Key.StartsWith("RightHand."))
                curves.Add(pair.Key.Replace("Hand.", " ").Replace(".", " "), pair.Value);
        if (!saved.HumanMotion.MuscleNames.SequenceEqual(names)) throw new InvalidDataException("Muscle names changed.");

        var direct = Unilacrum.Editor.HumanMotionImporter.Import(clip);
        if (direct.SampleCount != saved.SampleCount || !direct.HumanMotion.MuscleNames.SequenceEqual(names))
            throw new InvalidDataException("Imported Humanoid grid differs.");
        string targetName = model == "Grip" ? "FingerHuman" : "TallHuman";
        using var targetInput = File.OpenRead(targetName + ".ulac");
        var targetScene = ScenePackage.Read(targetInput);
        using var target = UnityScene.Export(targetScene);
        var expected = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/" + targetName + ".fbx"));
        try
        {
            var animator = expected.GetComponent<Animator>();
            using var handler = new HumanPoseHandler(animator.avatar, animator.transform);
            var bones = target.Roots.Single().GetComponentsInChildren<Transform>(true).ToDictionary(t => t.name);
            var reference = expected.GetComponentsInChildren<Transform>(true);
            for (int frame = 0; frame < saved.SampleCount; frame++)
            {
                float t = frame / clip.frameRate;
                float V(string property) => curves[property].Evaluate(t);
                var pose = new HumanPose
                {
                    bodyPosition = new Vector3(V("RootT.x"), V("RootT.y"), V("RootT.z")),
                    bodyRotation = new Quaternion(V("RootQ.x"), V("RootQ.y"), V("RootQ.z"), V("RootQ.w")).normalized,
                    muscles = names.Select(n => curves.TryGetValue(n, out var curve) ? curve.Evaluate(t) : 0f).ToArray()
                };
                var imported = direct.HumanMotion.Samples[frame];
                var sample = saved.HumanMotion.Samples[frame];
                var native = converted.Samples[frame];
                string label = model + " frame " + frame;
                var body = native.BodyPosition;
                var turn = native.BodyRotation;
                CheckVector(pose.bodyPosition, new Vector3(body.X, body.Y, body.Z), label + " converted body");
                CheckBoneRotation(pose.bodyRotation, new Quaternion(turn.X, turn.Y, turn.Z, turn.W), label + " converted orientation");
                // The off-axis knee in OffsetGoals needs a numerical twist solve.
                float limit = model == "OffsetGoals" ? .005f : Tolerance;
                for (int i = 0; i < names.Length; i++)
                    if (NumericChecks.Differs(Math.Abs(pose.muscles[i] - native.Muscles[i]), limit))
                        throw new InvalidDataException(label + " converted muscle mismatch " + names[i]);
                if (!imported.Muscles.SequenceEqual(pose.muscles))
                    throw new InvalidDataException("Imported muscle curve mismatch " + model);
                if (model == "Grip" && frame == 30 &&
                    Math.Abs(imported.Muscles[Array.IndexOf(names, "Right Ring Spread")]) < .01f)
                    throw new InvalidDataException("Finger spread missing.");
                CheckVector(pose.bodyPosition, new Vector3(imported.BodyPosition.X, imported.BodyPosition.Y, imported.BodyPosition.Z), "imported body");
                var orientation = imported.BodyRotation;
                CheckBoneRotation(pose.bodyRotation, new Quaternion(orientation.X, orientation.Y, orientation.Z, orientation.W), "imported orientation");
                var p = sample.BodyPosition;
                var q = sample.BodyRotation;
                CheckVector(pose.bodyPosition, new Vector3(p.X, p.Y, p.Z), label + " body");
                CheckBoneRotation(pose.bodyRotation, new Quaternion(q.X, q.Y, q.Z, q.W), label + " orientation");
                for (int i = 0; i < names.Length; i++)
                    CheckNumber(pose.muscles[i], sample.Muscles[i], label + " " + names[i]);
                foreach (HumanGoal goal in Enum.GetValues(typeof(HumanGoal)))
                {
                    var g = sample.GetGoal(goal);
                    var position = new Vector3(V(goal + "T.x"), V(goal + "T.y"), V(goal + "T.z"));
                    var rotation = new Quaternion(V(goal + "Q.x"), V(goal + "Q.y"), V(goal + "Q.z"), V(goal + "Q.w"));
                    var convertedGoal = native.GetGoal(goal);
                    var goalPosition = convertedGoal.Position;
                    var goalRotation = convertedGoal.Rotation;
                    CheckVector(position, new Vector3(goalPosition.X, goalPosition.Y, goalPosition.Z), label + " converted " + goal);
                    CheckBoneRotation(rotation.normalized, new Quaternion(goalRotation.X, goalRotation.Y, goalRotation.Z, goalRotation.W), label + " converted " + goal);
                    var read = imported.GetGoal(goal);
                    CheckVector(position, new Vector3(read.Position.X, read.Position.Y, read.Position.Z), "imported " + goal);
                    CheckBoneRotation(rotation.normalized, new Quaternion(read.Rotation.X, read.Rotation.Y, read.Rotation.Z, read.Rotation.W), "imported " + goal);
                    CheckVector(position, new Vector3(g.Position.X, g.Position.Y, g.Position.Z), label + " " + goal);
                    CheckBoneRotation(rotation.normalized, new Quaternion(g.Rotation.X, g.Rotation.Y, g.Rotation.Z, g.Rotation.W), label + " " + goal);
                    var world = HumanMotion.GetIKGoal(sample, goal, animator.humanScale);
                    CheckVector((pose.bodyPosition + pose.bodyRotation * position) * animator.humanScale,
                        world.position, label + " world " + goal);
                }
                handler.SetHumanPose(ref pose);
                HumanMotion.Apply(target, targetScene.Roots.Single().Id, saved, frame / saved.FrameRate);
                foreach (var bone in reference)
                {
                    if (bone == expected.transform) continue;
                    var actual = bones[bone.name];
                    CheckVector(bone.position, actual.position, label + " " + bone.name + " position");
                    CheckBoneRotation(bone.rotation, actual.rotation, label + " " + bone.name + " rotation");
                }
            }
        }
        finally { UnityEngine.Object.DestroyImmediate(expected); }
        NumericChecks.Report("human-motion-" + model);
        Debug.Log("HUMAN_MOTION_OK " + model);
    }

    private static void VerifyPrimitives()
    {
        for (int i = 0; i < 17; i++)
        {
            string name = "Primitive" + i;
            var source = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/{name}.fbx");
            using var input = File.OpenRead(name + ".ulac");
            using var result = UnityScene.Export(ScenePackage.Read(input));
            var target = result.Roots.Single();
            var a = source.GetComponentInChildren<MeshFilter>().sharedMesh;
            var b = target.GetComponentInChildren<MeshFilter>().sharedMesh;
            if (source.GetComponentInChildren<MeshRenderer>().sharedMaterials.Length !=
                target.GetComponentInChildren<MeshRenderer>().sharedMaterials.Length ||
                a.vertexCount != b.vertexCount || a.subMeshCount != b.subMeshCount ||
                a.GetTopology(0) != b.GetTopology(0) || a.GetIndexCount(0) != b.GetIndexCount(0))
                throw new InvalidDataException($"{name} renderer or mesh differs.");
            var left = a.triangles;
            var right = b.triangles;
            for (int k = 0; k < left.Length; k++)
                if (Vector3.Distance(a.vertices[left[k]], b.vertices[right[k]]) > Tolerance)
                    throw new InvalidDataException($"{name} corner differs at {k}.");
        }
        Debug.Log("PRIMITIVES_OK");
    }

    private static void VerifyColliderMeshes()
    {
        for (int i = 0; i < 26; i++)
        {
            string name = $"LegacyHit{i}";
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/{name}.fbx");
            using var input = File.OpenRead(name + ".ulac");
            using var result = UnityScene.Export(ScenePackage.Read(input));
            var expected = asset.GetComponentsInChildren<MeshCollider>(true);
            var actual = result.Roots.Single().GetComponentsInChildren<MeshCollider>(true);
            if (actual.Length != expected.Length) throw new InvalidDataException(name + " collider count");
            foreach (var original in expected)
            {
                var copy = actual.Single(c => c.name == original.name);
                static Mesh BaseMesh(MeshCollider c) => c.TryGetComponent<MeshFilter>(out var filter)
                    ? filter.sharedMesh : c.GetComponent<SkinnedMeshRenderer>().sharedMesh;
                if (copy.sharedMesh != BaseMesh(copy) || original.sharedMesh != BaseMesh(original) ||
                    copy.sharedMesh.name != original.sharedMesh.name || copy.convex != original.convex ||
                    copy.cookingOptions != original.cookingOptions || copy.isTrigger != original.isTrigger)
                    throw new InvalidDataException(name + " collider mesh or settings");
                CheckVector(copy.sharedMesh.bounds.center, original.sharedMesh.bounds.center, name + " collider center");
                CheckVector(copy.sharedMesh.bounds.extents, original.sharedMesh.bounds.extents, name + " collider extents");
            }
        }
        Debug.Log("COLLIDER_MESHES_OK");
    }

    private static void VerifySkinBounds()
    {
        var models = new[] { "Deformed", "Animated", "Weights", "FlexJoined", "FlexSplit", "ShapeWeights",
            "VisibilityOnlyShape", "VisibilityOnlySkin", "ZMotion", "LoopArm", "Travel", "Lift", "MeshFlags8",
            "Signals", "SkinPair00", "FlexInbetween", "FlexLaterSplit", "FlexQuad300", "SkinOverlap",
            "Weights6_0", "SkinRigid" };
        foreach (string name in models.Concat(Enumerable.Range(0, 8).Select(i => "Bound" + i))
            .Concat(Enumerable.Range(0, 4).Select(i => "BoundMove" + i)))
        {
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/" + name + ".fbx");
            var original = asset.GetComponentInChildren<SkinnedMeshRenderer>(true);
            using var input = File.OpenRead(name + ".ulac");
            var scene = ScenePackage.Read(input);
            using var result = UnityScene.Export(scene);
            var copy = result.Roots.Single().GetComponentInChildren<SkinnedMeshRenderer>(true);
            if (original.quality != copy.quality || original.updateWhenOffscreen != copy.updateWhenOffscreen ||
                original.skinnedMotionVectors != copy.skinnedMotionVectors)
                throw new InvalidDataException(name + " skinned renderer flags differ.");
            CheckVector(original.sharedMesh.bounds.center, copy.sharedMesh.bounds.center, name + " mesh center");
            CheckVector(original.sharedMesh.bounds.extents, copy.sharedMesh.bounds.extents, name + " mesh extents");
            CheckVector(original.localBounds.center, copy.localBounds.center, name + " renderer center");
            CheckVector(original.localBounds.extents, copy.localBounds.extents, name + " renderer extents");
            if (name.StartsWith("BoundMove", StringComparison.Ordinal))
            {
                var clip = AssetDatabase.LoadAllAssetsAtPath($"Assets/{name}.fbx").OfType<AnimationClip>()
                    .Single(c => !c.name.StartsWith("__preview__", StringComparison.Ordinal));
                var source = UnityEngine.Object.Instantiate(asset);
                try
                {
                    var targets = result.Roots.Single().GetComponentsInChildren<Transform>().ToDictionary(n => n.name);
                    void Compare()
                    {
                        foreach (var child in source.GetComponentsInChildren<Transform>().Skip(1))
                        {
                            var target = targets[child.name];
                            CheckVector(child.localPosition, target.localPosition, name + " " + child.name);
                            CheckVector(child.localScale, target.localScale, name + " scale");
                            CheckBoneRotation(child.localRotation, target.localRotation, name + " rotation");
                        }
                    }
                    Compare();
                    foreach (var t in new[] { 0f, .5f, 1f })
                    {
                        clip.SampleAnimation(source, t);
                        result.SampleAnimation(scene.Animations.Single(), t);
                        Compare();
                    }
                }
                finally { UnityEngine.Object.DestroyImmediate(source); }
            }
            if (name != "Deformed") continue;

            copy.quality = SkinQuality.Bone2;
            copy.skinnedMotionVectors = false;
            copy.localBounds = new Bounds(new Vector3(-2, 1, 3), new Vector3(4, 6, 8));
            var node = scene.Nodes.Single(n => n.Deformation != null);
            UnityScene.CaptureDeformation(node, copy, t => scene.Nodes.Single(n => n.Name == t.name).Id);
            using var bytes = new MemoryStream();
            ScenePackage.Write(bytes, scene);
            bytes.Position = 0;
            using var captured = UnityScene.Export(ScenePackage.Read(bytes));
            var restored = captured.Roots.Single().GetComponentInChildren<SkinnedMeshRenderer>(true);
            if (restored.quality != copy.quality || restored.skinnedMotionVectors ||
                restored.localBounds != copy.localBounds || restored.sharedMesh.bounds != copy.sharedMesh.bounds)
                throw new InvalidDataException(name + " custom skinned renderer settings differ.");
        }
        Debug.Log("SKIN_BOUNDS_OK");
    }

    private static void VerifyMeshSettings()
    {
        for (int i = 0; i < 10; i++)
        {
            string name = "MeshFlags" + i;
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/" + name + ".fbx");
            var skin = asset.GetComponentInChildren<SkinnedMeshRenderer>();
            var original = skin ? skin.sharedMesh : asset.GetComponentInChildren<MeshFilter>().sharedMesh;
            bool generate = i < 5 || i >= 8;
            if (original.isReadable != (i % 2 == 1) ||
                (original.indexFormat == UnityEngine.Rendering.IndexFormat.UInt32) != (i % 3 == 2))
                throw new InvalidDataException(name + " unexpected source flags.");
            void CheckFlags(Mesh mesh)
            {
                if (mesh.name != original.name || mesh.isReadable != original.isReadable || mesh.indexFormat != original.indexFormat ||
                    mesh.uv2.Length != original.uv2.Length && !generate)
                    throw new InvalidDataException(name + " CPU access, index width or UV count differs.");
            }
            foreach (string suffix in new[] { "", ".assimp" })
            {
                if (suffix != "" && i is not (0 or 1 or 2 or 6 or 7)) continue;
                using var file = File.OpenRead(name + suffix + ".ulac");
                var scene = ScenePackage.Read(file);
                using var output = UnityScene.Export(scene);
                var root = output.Roots.Single();
                var mesh = skin ? root.GetComponentInChildren<SkinnedMeshRenderer>().sharedMesh :
                    root.GetComponentInChildren<MeshFilter>().sharedMesh;
                CheckFlags(mesh);
                if (generate)
                {
                    var uv = mesh.uv2;
                    if (original.uv2.Length != original.vertexCount || uv.Length != mesh.vertexCount ||
                        uv.Any(v => v.x <= 0 || v.x >= 1 || v.y <= 0 || v.y >= 1))
                        throw new InvalidDataException(name + " invalid lightmap coordinates.");
                    var min = new List<Vector2>();
                    var max = new List<Vector2>();
                    for (int part = 0; part < mesh.subMeshCount; part++)
                    {
                        var indices = mesh.GetIndices(part);
                        int width = mesh.GetTopology(part) == MeshTopology.Quads ? 4 : 3;
                        for (int k = 0; k < indices.Length; k += width)
                        {
                            var face = indices.Skip(k).Take(width).Select(j => uv[j]).ToArray();
                            var a = face[1] - face[0];
                            var b = face[2] - face[0];
                            if (Mathf.Abs(a.x * b.y - b.x * a.y) < .00001f)
                                throw new InvalidDataException(name + " collapsed lightmap face.");
                            min.Add(face.Aggregate(Vector2.Min));
                            max.Add(face.Aggregate(Vector2.Max));
                        }
                    }
                    if ((i == 1 || i == 4 || i == 8) && !(max[0].x < min[1].x || max[1].x < min[0].x ||
                        max[0].y < min[1].y || max[1].y < min[0].y))
                        throw new InvalidDataException(name + " overlapping lightmap islands.");
                    if (i == 8 && mesh.vertexCount != 6 || i == 9 && mesh.vertexCount != 4)
                        throw new InvalidDataException(name + " unexpected lightmap vertex split " + mesh.vertexCount);
                }
                if (skin)
                {
                    var map = original.vertices.Select(v => Array.FindIndex(mesh.vertices, p => p == v)).ToArray();
                    if (map.Contains(-1)) throw new InvalidDataException(name + " missing skinned position.");
                    VerifySkinPose(name, asset, root.GetComponentInChildren<SkinnedMeshRenderer>(), map, true);
                }
                if (suffix != "") continue;
                var node = scene.Nodes.Single(n => n.MeshId.Length != 0);
                node.MeshId = UnityScene.CaptureMesh(scene, "captured", original).Id;
                if (skin) UnityScene.CaptureDeformation(node, skin, t => scene.Nodes.Single(n => n.Name == t.name).Id);
                using var bytes = new MemoryStream();
                ScenePackage.Write(bytes, scene);
                bytes.Position = 0;
                using var restored = UnityScene.Export(ScenePackage.Read(bytes));
                var copy = skin ? restored.Roots.Single().GetComponentInChildren<SkinnedMeshRenderer>().sharedMesh :
                    restored.Roots.Single().GetComponentInChildren<MeshFilter>().sharedMesh;
                CheckFlags(copy);
                if (skin)
                    VerifySkinPose(name + " captured", asset, restored.Roots.Single().GetComponentInChildren<SkinnedMeshRenderer>(),
                        Enumerable.Range(0, original.vertexCount).ToArray(), true);
                if (!copy.vertices.SequenceEqual(original.vertices) || copy.blendShapeCount != original.blendShapeCount ||
                    !copy.bindposes.SequenceEqual(original.bindposes) || copy.subMeshCount != original.subMeshCount)
                    throw new InvalidDataException(name + " captured mesh geometry differs.");
                for (int part = 0; part < original.subMeshCount; part++)
                    if (original.GetTopology(part) != copy.GetTopology(part) || !original.GetIndices(part).SequenceEqual(copy.GetIndices(part)))
                        throw new InvalidDataException(name + " captured topology differs.");
                var left = new List<Vector2>();
                var right = new List<Vector2>();
                for (int channel = 0; channel < 8; channel++)
                {
                    original.GetUVs(channel, left);
                    copy.GetUVs(channel, right);
                    if (!left.SequenceEqual(right)) throw new InvalidDataException(name + " captured UV" + channel + " differs.");
                }
            }
        }
        Debug.Log("MESH_SETTINGS_OK");
    }

    private static void VerifyKeepQuads()
    {
        for (int i = 0; i < 10; i++)
        {
            string name = "KeepQuad" + i;
            var source = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/{name}.fbx");
            using var input = File.OpenRead(name + ".ulac");
            using var result = UnityScene.Export(ScenePackage.Read(input));
            var target = result.Roots.Single();
            var a = source.GetComponentInChildren<MeshFilter>().sharedMesh;
            var b = target.GetComponentInChildren<MeshFilter>().sharedMesh;
            var expected = source.GetComponentInChildren<Renderer>().sharedMaterials;
            var actual = target.GetComponentInChildren<Renderer>().sharedMaterials;
            if (a.subMeshCount != b.subMeshCount || expected.Length != actual.Length)
                throw new InvalidDataException($"{name} submesh or material count differs.");
            for (int j = 0; j < a.subMeshCount; j++)
            {
                var left = a.GetIndices(j);
                var right = b.GetIndices(j);
                if (a.GetTopology(j) != b.GetTopology(j) || left.Length != right.Length ||
                    Vector4.Distance(expected[j].color, actual[j].color) > Tolerance)
                    throw new InvalidDataException($"{name} topology or material differs at {j}.");
                for (int k = 0; k < left.Length; k++)
                    if (Vector3.Distance(a.vertices[left[k]], b.vertices[right[k]]) > Tolerance ||
                        Vector3.Distance(a.normals[left[k]], b.normals[right[k]]) > Tolerance ||
                        (i >= 8 && Vector2.Distance(a.uv[left[k]], b.uv[right[k]]) > Tolerance))
                        throw new InvalidDataException($"{name} corner differs at {j}/{k}.");
            }
        }
        Debug.Log("KEEP_QUADS_OK");
    }

    private static void VerifyLods()
    {
        var cases = new[] { "Diff", "Bare", "NoUnder", "More", "Missing", "Partial", "Nested",
            "Parent", "Digit", "NoZero", "Gap", "Low", "Other", "Custom0", "Custom1", "Custom2", "Custom3", "Custom4",
            "Space", "Order", "Deep", "Signed" };
        foreach (string kind in cases.Concat(Enumerable.Range(1, 9).Select(i => i.ToString()))
            .Concat(Enumerable.Range(0, 8).Select(i => "Native" + i)))
        foreach (string suffix in new[] { "", ".assimp" })
        {
            var source = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Level{kind}.fbx");
            string name = "Level" + kind + suffix;
            using var input = File.OpenRead(name + ".ulac");
            var scene = ScenePackage.Read(input);
            var stored = scene.Roots.Single().Lods;
            using var result = UnityScene.Export(scene);
            var originalNames = source.GetComponentsInChildren<MeshFilter>(true).Select(m => m.sharedMesh.name).OrderBy(n => n);
            var copiedNames = result.Roots.Single().GetComponentsInChildren<MeshFilter>(true).Select(m => m.sharedMesh.name).OrderBy(n => n);
            if (!originalNames.SequenceEqual(copiedNames))
                throw new InvalidDataException($"{name} mesh names differ: {string.Join(",", originalNames)} vs {string.Join(",", copiedNames)}.");
            var expected = source.GetComponentsInChildren<LODGroup>(true).SingleOrDefault();
            var actual = result.Roots.Single().GetComponentsInChildren<LODGroup>(true).SingleOrDefault();
            if ((bool)expected != (bool)actual || (kind == "2" && !expected))
                throw new InvalidDataException($"LOD group presence differs for {name}.");
            if (!expected) continue;
            if (expected.name != actual.name || expected.lodCount != actual.lodCount ||
                Vector3.Distance(expected.localReferencePoint, actual.localReferencePoint) > Tolerance ||
                Mathf.Abs(expected.size - actual.size) > Tolerance)
                throw new InvalidDataException($"LOD bounds or count differ for {name}: {expected.localReferencePoint}/{expected.size} vs {actual.localReferencePoint}/{actual.size}.");
            var left = expected.GetLODs();
            var right = actual.GetLODs();
            for (int i = 0; i < left.Length; i++)
            {
                float height = left[i].screenRelativeTransitionHeight;
                float exported = right[i].screenRelativeTransitionHeight;
                if (stored[i].ScreenRelativeTransitionHeight != height ||
                    !left[i].renderers.Select(r => r.name).SequenceEqual(right[i].renderers.Select(r => r.name)))
                    throw new InvalidDataException($"LOD {i} differs for {name}.");
                if (i > 0 && height >= left[i - 1].screenRelativeTransitionHeight)
                {
                    float previous = left[i - 1].screenRelativeTransitionHeight;
                    if (!(exported < previous && previous - exported < 1e-8f))
                        throw new InvalidDataException($"Unexpected adjusted threshold for {name}.");
                }
                else if (exported != Mathf.Clamp01(height)) throw new InvalidDataException($"LOD threshold differs for {name}.");
            }
        }
        Debug.Log("LOD_GROUPS_OK");
    }

    public static void VerifyAll()
    {
        FbxProbe.Verify();
        VerifyPrimitives();
        VerifyColliderMeshes();
        VerifySkinBounds();
        VerifyMeshSettings();
        VerifyKeepQuads();
        VerifyLods();
        AnimatedProbe.VerifyNames();
        VerifyAttributes();
        using (var input = File.OpenRead("ExtraUV.ulac"))
        using (var result = UnityScene.Export(ScenePackage.Read(input)))
            TriangleFixture.Compare("ExtraUV", AssetDatabase.LoadAssetAtPath<GameObject>("Assets/ExtraUV.fbx"),
                result.Roots.Single(), m => m.color);
        foreach (int mode in new[] { 1, 2 })
            foreach (string variant in new[] { "Factor", "NoColor", "NoFactor", "Transparency", "Opacity",
                                             "Tint", "Endpoint", "EndpointTint", "Both", "Zero", "Hdr",
                                             "Glow", "GlowOff", "GlowDefault", "GlowGlass", "Phong", "PhongHigh",
                                             "PhongExponent", "PhongBoth", "PhongGlass", "PhongDefault", "LambertShine" })
            {
                string name = $"MatMode{mode}{variant}";
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/{name}.fbx");
                using var input = File.OpenRead(name + ".ulac");
                using var result = UnityScene.Export(ScenePackage.Read(input));
                TriangleFixture.Compare(name, asset, result.Roots.Single(), m => m.color);
            }
        VerifyAvatars();
        VerifyMixedRigs();
        VerifyOptimizedRigs();
        VerifyHumanoidSource("SourceSnapshot");
        Debug.Log("HUMAN_SOURCE_OK");
        VerifyHumanoid("Human");
        VerifyHumanoid("AutoHuman");
        VerifyHumanoid("TallHuman");
        VerifyHumanMotion("Wave");
        VerifyHumanMotion("Stride");
        VerifyHumanMotion("Reach");
        VerifyHumanMotion("Grip");
        VerifyHumanPlayback();
        VerifyMaskedWave();
        VerifyReducedGrip();
        VerifyCurveWeights();
        VerifyHumanMotion("OffsetGoals");
        VerifyHumanoid("PrefixHuman");
        VerifyHumanoid("SideHuman");
        VerifyHumanoid("NestedHuman");
        VerifyHumanoid("ScaledHuman");
        VerifyHumanoid("AposeHuman");
        VerifyHumanoid("OffsetHuman");
        VerifyHumanoid("BentHuman");
        VerifyHumanoid("MildHuman");
        VerifyHumanoid("FingerHuman");
        VerifyHumanoid("JointHuman");
        VerifyHumanoid("PartialHuman");
        VerifyHumanoid("CurlHuman");
        foreach (string torso in new[] { "SingleSpine", "ShortChest", "UpperTorso", "NumberedTorso", "LowShoulders" })
            VerifyHumanoid(torso);
        for (int count = 4; count <= 11; count++) VerifyHumanoid($"Torso{count}");
        foreach (string name in new[] { "ColliderSample", "ColliderMulti", "ColliderDeformed" })
        {
            bool expected = name != "ColliderDeformed";
            using var input = File.OpenRead("../" + name + ".ulac");
            using var copy = UnityScene.Export(ScenePackage.Read(input));
            FbxProbe.VerifyCollider(AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/{name}.fbx"), expected);
            FbxProbe.VerifyCollider(copy.Roots.Single(), expected);
        }
        Debug.Log("COLLIDERS_OK");
        FbxProbe.VerifyEmbedded("Layers");
        NumericChecks.Report("layers");
        Verify();
        VerifyVisibility();
        VerifyLights("Lamp");
        VerifyLights("LampLimits");
        VerifyLights("BakeLamp");
        VerifyCameras("BakeCam");
        VerifyCameras("Cam");
        VerifyCameras("SimpleCam");
        VerifyLookAt();
        VerifyConstraints();
        foreach (string kind in new[] { "Reverse", "Close", "Negative", "Small", "Tiny", "Wide", "Zero", "NegLens" })
        {
            VerifyCameras("CamLimit" + kind);
            VerifyCameras("CamLimitSimple" + kind);
        }
        foreach (var prefix in new[] { "Unused", "ExtraBone" })
            for (int i = 0; i < 6; i++)
                for (int mode = 0; mode < 2; mode++)
                    VerifyWeights(prefix + i + mode);
        foreach (var (prefix, count) in new[] { ("Signed", 6), ("AuxBone", 8), ("Palette", 5), ("OrderBone", 5), ("Branch", 8), ("Tree", 8), ("ZeroScale", 8), ("Collapse", 8) })
            for (int i = 0; i < count; i++) VerifyWeights(prefix + i);
        for (int i = 0; i < 8; i++)
        {
            var name = "NoCluster" + i;
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/" + name + ".fbx");
            using var input = File.OpenRead(name + ".ulac");
            var scene = ScenePackage.Read(input);
            using var result = UnityScene.Export(scene);
            var source = asset.GetComponentInChildren<Renderer>();
            var copy = result.Roots.Single().GetComponentInChildren<Renderer>();
            if (!source || !copy || source.GetType() != copy.GetType())
                throw new InvalidDataException(name + " renderer kind");
            if (source is not SkinnedMeshRenderer original) continue;
            var restored = (SkinnedMeshRenderer)copy;
            if (original.updateWhenOffscreen != restored.updateWhenOffscreen ||
                original.sharedMesh.GetAllBoneWeights().Length != 0 || restored.sharedMesh.GetAllBoneWeights().Length != 0 ||
                original.sharedMesh.blendShapeCount != restored.sharedMesh.blendShapeCount ||
                !original.sharedMesh.bindposes.SequenceEqual(restored.sharedMesh.bindposes) ||
                !original.bones.Select(t => t.name).SequenceEqual(restored.bones.Select(t => t.name)) ||
                original.rootBone?.name != restored.rootBone?.name)
                throw new InvalidDataException(name + " empty skin differs");
            CheckVector(original.localBounds.center, restored.localBounds.center, name + " empty skin center");
            CheckVector(original.localBounds.extents, restored.localBounds.extents, name + " empty skin extents");
            var node = scene.Nodes.Single(n => n.Deformation != null);
            UnityScene.CaptureDeformation(node, original, t => scene.Nodes.Single(n => n.Name == t.name).Id);
            scene.Validate();
        }
        Debug.Log("BONE_PALETTE_OK");
        VerifyWeights("Weights", 4);
        VerifyWeights("Weights2_0.001", 2);
        VerifyWeights("Weights6_0.001", 6);
        VerifyWeights("Weights6_0.1", 4);
        VerifyWeights("Weights6_0.45", 1);
        VerifyWeights("Weights6_0", 6);
        NumericChecks.Report("weights");
        AnimatedProbe.Verify();
        VerifyRemap();
        TextureProbe.Verify();
        VerifyWeld("UnmergedWeld", 4);
        VerifyWeld("UnmergedNearUV", 4);
        VerifyWeld("UnmergedSeam", 5);
        VerifyWeld("UnmergedMirror", 6);
        VerifyWeld("Weld", 4);
        for (int mode = 0; mode <= 4; mode++) VerifyWeld("CalcNormal" + mode, 4);
        VerifyWeld("CalcNormalSharp", 6);
        VerifyWeld("CalcNormalNone", 6);
        VerifyWeld("CalcNormalNoGroups", 6);
        VerifyWeld("CalcNormalGroups", 4);
        VerifyWeld("CalcNormalHardGroups", 6);
        VerifyWeld("CalcNormalMissing", 4);
        VerifyWeld("CalcNormalFanLegacy", 7, 3);
        VerifyWeld("CalcNormalFanSharp", 9, 3);
        VerifyWeld("CalcNormalFanChain", 5, 3);
        VerifyWeld("CalcNormalFanPoint", 7, 3);
        VerifyWeld("CalcNormalFanSplit", 5, 3);
        VerifyWeld("CalcNormalEdgeACB30", 7, 3);
        VerifyWeld("CalcNormalEdgeCAB30", 9, 3);
        VerifyWeld("CalcNormalEdgeABCD30", 8, 4);
        VerifyWeld("CalcNormalEdgeACBD30", 8, 4);
        VerifyWeld("CalcNormalEdgeACDB30", 10, 4);
        VerifyWeld("CalcNormalEdgeACDB80", 8, 4);
        VerifyWeld("CalcNormalSlotsABCD0100", 8, 4, 2);
        VerifyWeld("CalcNormalSlotsABCD1011", 8, 4, 2);
        VerifyWeld("CalcNormalSlotsACDB0110", 10, 4, 2);
        VerifyWeld("CalcNormalSlotsACDB1001", 10, 4, 2);
        for (int mode = 0; mode <= 4; mode++) VerifyWeld($"QuadNormals{mode}_80", 5, 3);
        VerifyWeld("QuadNormals4_10", 7, 3);
        VerifyWeld("Seam", 5);
        VerifyWeld("ColorMerge", 4);
        VerifyWeld("ColorSplit", 5);
        VerifyWeld("AlphaSplit", 5);
        VerifyWeld("NearUV", 4);
        VerifyWeld("FarUV", 5);
        VerifyWeld("NearNormal", 4);
        VerifyWeld("FarNormal", 5);
        VerifyWeld("NormalInside", 4);
        VerifyWeld("NormalOutside", 5);
        VerifyWeld("TangentInside", 4);
        VerifyWeld("TangentOutside", 6);
        VerifyWeld("Skew", 4);
        VerifyWeld("Mirror", 6);
        VerifyWeld("SplitEdge", 6);
        VerifyWeld("SmoothEdge", 4);
        VerifyWeld("Opposite", 6);
        VerifyWeld("Degenerate", 4);
        VerifyWeld("Collapsed", 4);
        NumericChecks.Report("weld");
        foreach (var shape in new[] { "Square", "Wide", "Short", "Bent", "Concave" })
        {
            VerifyWeld("Quad" + shape, 4);
            VerifyWeld("Quad" + shape + "Rotated", 4);
        }
        NumericChecks.Report("quads");
        for (int n = 5; n <= 9; n++)
            foreach (var kind in new[] { "Round", "Notch" })
                VerifyWeld($"Ngon{n}{kind}", n, n - 2);
        for (int axis = 0; axis < 3; axis++)
            for (int reverse = 0; reverse < 2; reverse++)
                VerifyWeld($"NgonAxis{axis}_{reverse}", 7, 5);
        VerifyWeld("NgonLarge", 384, 382);
        foreach (int n in new[] { 12, 20 })
            foreach (int offset in new[] { 0, 1, 2, n / 2 - 1, n / 2, n - 1 })
                VerifyWeld($"NgonCut{n}_{offset}", n, n - 2);
        foreach (int n in new[] { 5, 6 })
            foreach (int slope in new[] { 99, 101 })
                foreach (int bend in new[] { -15, 15 })
                    VerifyWeld($"NgonTilt{n}_{slope}_{bend}", n, n - 2);
        NumericChecks.Report("ngons");
    }

    private static void VerifyVisibility()
    {
        foreach (var kind in new[] { "Hidden", "Parent", "Independent", "Ignored", "Fraction", "Skin", "OnlySkin", "OnlyShape" })
        {
            string name = "Visibility" + kind;
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/{name}.fbx");
            using var stream = File.OpenRead(name + ".ulac");
            var scene = ScenePackage.Read(stream);
            using var result = UnityScene.Export(scene);
            bool skinned = kind is "Skin" or "OnlySkin" or "OnlyShape";
            bool enabled = skinned || kind is "Independent" or "Ignored" or "Fraction";
            foreach (var root in new[] { asset, result.Roots.Single() })
            {
                var renderer = root.GetComponentsInChildren<Renderer>(true).Single();
                if (renderer.enabled != enabled || renderer.GetComponentsInParent<Transform>(true).Any(t => !t.gameObject.activeSelf) ||
                    (renderer is SkinnedMeshRenderer) != skinned)
                    throw new InvalidDataException($"{name} renderer or GameObject visibility differs.");
            }
            if (skinned)
            {
                scene.Nodes.Single(n => n.MeshId.Length > 0).RendererEnabled = false;
                using var hidden = UnityScene.Export(scene);
                if (hidden.Roots.Single().GetComponentInChildren<SkinnedMeshRenderer>().enabled)
                    throw new InvalidDataException("Explicit renderer override lost.");
            }
        }
        Debug.Log("VISIBILITY_OK");
    }

    private static void VerifyWeights(string name, int strongestCount = 0)
    {
        var asset = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/{name}.fbx");
        using var stream = File.OpenRead(name + ".ulac");
        using var result = UnityScene.Export(ScenePackage.Read(stream));
        var expected = asset.GetComponentInChildren<SkinnedMeshRenderer>();
        var actual = result.Roots.Single().GetComponentInChildren<SkinnedMeshRenderer>();
        var source = expected.sharedMesh;
        var copy = actual.sharedMesh;
        if (source.vertexCount != 3 || copy.vertexCount != 3 || strongestCount > 0 && expected.bones.Length != 6 ||
            !expected.bones.Select(t => t.name).SequenceEqual(actual.bones.Select(t => t.name)) ||
            expected.rootBone?.name != actual.rootBone?.name || source.bindposeCount != copy.bindposeCount)
            throw new InvalidDataException($"{name} skin hierarchy differs: {expected.rootBone} vs {actual.rootBone}, " +
                string.Join(",", expected.bones.Select(t => t.name)) + " vs " + string.Join(",", actual.bones.Select(t => t.name)));
        for (int i = 0; i < source.bindposeCount; i++)
            for (int k = 0; k < 16; k++) CheckNumber(source.bindposes[i][k], copy.bindposes[i][k], name + " bind pose " + i);
        CheckVector(source.bounds.center, copy.bounds.center, name + " mesh center");
        CheckVector(source.bounds.extents, copy.bounds.extents, name + " mesh extents");
        if (expected.updateWhenOffscreen != actual.updateWhenOffscreen)
            throw new InvalidDataException($"{name} offscreen update differs.");
        CheckVector(expected.localBounds.center, actual.localBounds.center, name + " skin center");
        CheckVector(expected.localBounds.extents, actual.localBounds.extents, name + " skin extents");
        if (source.bindposeCount == 0) return;
        if (expected.quality != actual.quality)
            throw new InvalidDataException($"{name} skin quality differs.");
        var sizes = source.GetBonesPerVertex();
        var weights = source.GetAllBoneWeights();
        var copySizes = copy.GetBonesPerVertex();
        var copyWeights = copy.GetAllBoneWeights();
        var vertexMap = new int[source.vertexCount];
        int offset = 0;
        for (int i = 0; i < source.vertexCount; i++)
        {
            int j = Enumerable.Range(0, copy.vertexCount).Single(k => copy.vertices[k] == source.vertices[i]);
            vertexMap[i] = j;
            int start = 0;
            for (int k = 0; k < j; k++) start += copySizes[k];
            if (sizes[i] != copySizes[j] || sizes[i] == 0 ||
                (strongestCount > 0 && source.vertices[i] == Vector3.zero && sizes[i] != strongestCount))
                throw new InvalidDataException($"{name} vertex {i} influence count {sizes[i]} vs {copySizes[j]}.");
            for (int k = 0; k < sizes[i]; k++)
            {
                var a = weights[offset++];
                var b = copyWeights[start + k];
                CheckText(expected.bones[a.boneIndex].name, actual.bones[b.boneIndex].name, name + " bone");
                CheckNumber(a.weight, b.weight, name + " weight");
            }
        }

        VerifySkinPose(name, asset, actual, vertexMap);
    }

    private static void VerifySkinPose(string name, GameObject asset, SkinnedMeshRenderer actual, int[] vertexMap, bool blend = false)
    {
        // Rotate joints independently so mixed influences exercise the deformation method.
        var reference = UnityEngine.Object.Instantiate(asset);
        var bakedSource = new Mesh();
        var bakedCopy = new Mesh();
        try
        {
            var original = reference.GetComponentInChildren<SkinnedMeshRenderer>();
            foreach (var renderer in new[] { original, actual })
            {
                if (blend)
                    for (int i = 0; i < renderer.sharedMesh.blendShapeCount; i++)
                        renderer.SetBlendShapeWeight(i, 75);
                var bones = renderer.bones.OrderBy(bone => bone.name, StringComparer.Ordinal).ToArray();
                for (int k = 0; k < bones.Length; k++)
                {
                    bones[k].localPosition += new Vector3(0.01f * k, 0, 0.02f * (k + 1));
                    bones[k].localRotation *= Quaternion.Euler(13 * k, 20 * (k + 1), -7 * k);
                }
            }
            original.BakeMesh(bakedSource);
            actual.BakeMesh(bakedCopy);
            for (int i = 0; i < vertexMap.Length; i++)
                CheckVector(bakedSource.vertices[i], bakedCopy.vertices[vertexMap[i]], name + " skinned vertex");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(bakedCopy);
            UnityEngine.Object.DestroyImmediate(bakedSource);
            UnityEngine.Object.DestroyImmediate(reference);
        }
    }

    private static void VerifyWeld(string name, int expected, int triangles = 2, int slots = 1)
    {
        var asset = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/{name}.fbx");
        var source = asset.GetComponentInChildren<MeshFilter>().sharedMesh;
        using var input = File.OpenRead(name + ".ulac");
        using var result = UnityScene.Export(ScenePackage.Read(input));
        var copy = result.Roots.Single().GetComponentInChildren<MeshFilter>().sharedMesh;
        if (source.vertexCount != expected || copy.vertexCount != expected ||
            source.triangles.Length != triangles * 3 || copy.triangles.Length != triangles * 3)
            throw new InvalidDataException($"{name} vertex counts {source.vertexCount} vs {copy.vertexCount}.");
        var sourceVertices = source.vertices;
        var sourceColors = source.colors;
        var copyColors = copy.colors;
        if (sourceColors.Length != copyColors.Length)
            throw new InvalidDataException($"{name} vertex color count differs.");
        var sourceUv = source.uv;
        var sourceNormals = source.normals;
        var sourceTangents = source.tangents;
        var copyVertices = copy.vertices;
        var copyUv = copy.uv;
        var copyNormals = copy.normals;
        var copyTangents = copy.tangents;
        if (sourceUv.Length != copyUv.Length || sourceTangents.Length != copyTangents.Length)
            throw new InvalidDataException($"{name} UV or tangent channel length differs.");
        var map = new int[expected];
        for (int i = 0; i < expected; i++)
        {
            int j = Enumerable.Range(0, expected).Single(k =>
                Vector3.Distance(copyVertices[k], sourceVertices[i]) < Tolerance &&
                (sourceColors.Length == 0 || Vector4.Distance(copyColors[k], sourceColors[i]) < Tolerance) &&
                (sourceUv.Length == 0 || Vector2.Distance(copyUv[k], sourceUv[i]) < Tolerance) &&
                Vector3.Distance(copyNormals[k], sourceNormals[i]) < Tolerance &&
                Vector4.Distance(copyTangents[k], sourceTangents[i]) < Tolerance);
            map[i] = j;
            NumericChecks.Differs(Vector3.Distance(copyVertices[j], sourceVertices[i]), Tolerance);
            if (sourceColors.Length > 0) NumericChecks.Differs(Vector4.Distance(copyColors[j], sourceColors[i]), Tolerance);
            if (sourceUv.Length > 0) NumericChecks.Differs(Vector2.Distance(copyUv[j], sourceUv[i]), Tolerance);
            NumericChecks.Differs(Vector3.Distance(copyNormals[j], sourceNormals[i]), Tolerance);
            NumericChecks.Differs(Vector4.Distance(copyTangents[j], sourceTangents[i]), Tolerance);
        }
        // Canonicalize cyclic rotations but preserve triangle winding and multiplicity.
        static IEnumerable<(int, int, int)> Faces(int[] indices)
        {
            for (int i = 0; i < indices.Length; i += 3)
            {
                int a = indices[i], b = indices[i+1], c = indices[i+2];
                yield return a < b && a < c ? (a, b, c) : b < c ? (b, c, a) : (c, a, b);
            }
        }
        if (map.Distinct().Count() != expected || source.subMeshCount != slots || copy.subMeshCount != slots)
            throw new InvalidDataException($"{name} shared vertices or submesh count differ.");
        var originalMaterials = asset.GetComponentInChildren<MeshRenderer>().sharedMaterials;
        var copyMaterials = result.Roots.Single().GetComponentInChildren<MeshRenderer>().sharedMaterials;
        if (originalMaterials.Length != slots || copyMaterials.Length != slots)
            throw new InvalidDataException($"{name} material slot count differs.");
        for (int slot = 0; slot < slots; slot++)
        {
            if (!Faces(source.GetTriangles(slot).Select(i => map[i]).ToArray()).OrderBy(t => t)
                    .SequenceEqual(Faces(copy.GetTriangles(slot)).OrderBy(t => t)))
                throw new InvalidDataException($"{name} slot {slot} triangles or winding differ.");
            if (slots > 1 && NumericChecks.Differs(
                    Vector4.Distance(originalMaterials[slot].color, copyMaterials[slot].color), Tolerance))
                throw new InvalidDataException($"{name} slot {slot} material color differs.");
        }
        Debug.Log($"WELD_OK {name} vertices={expected}");
    }

    private static void VerifyRemap()
    {
        using var stream = File.OpenRead("Remapped.ulac");
        var scene = ScenePackage.Read(stream);
        var borrowed = new Material(Shader.Find("Unlit/Color"));
        try
        {
            using (var result = UnityScene.Export(scene, null, null, null, link =>
                link.Guid == "11111111111111111111111111111111" && link.FileId == 2100000 && link.Type == 2
                    ? borrowed : null))
            {
                if (result.Roots.Single().GetComponentInChildren<MeshRenderer>().sharedMaterial != borrowed)
                    throw new InvalidDataException("External material was not resolved.");
            }
            if (!borrowed) throw new InvalidDataException("Borrowed material was destroyed.");
        }
        finally { UnityEngine.Object.DestroyImmediate(borrowed); }
        Debug.Log("REMAP_OK");
    }

    public static void Verify()
    {
        var sourceModel = Observe(AssetDatabase.LoadAssetAtPath<GameObject>(SourcePath), SourcePath);
        using var stream = File.OpenRead(PackagePath);
        using var exported = UnityScene.Export(ScenePackage.Read(stream));
        if (exported.Roots.Count != 1)
            throw new InvalidDataException($"Expected one root in {PackagePath}.");
        var exportedModel = Observe(exported.Roots[0], PackagePath);
        Compare(sourceModel, exportedModel);
        foreach (string name in new[] { "SkinRigid", "SkinDualQuaternion", "SkinBlend",
            "SkinSplit", "SkinSplitReverse", "SkinOverlap", "SkinOverlapReverse" })
        {
            string path = $"Assets/{name}.fbx";
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            int boneCount = name is "SkinSplit" or "SkinSplitReverse" or "SkinOverlapReverse" ? 1 : 2;
            var reference = Observe(asset, path, boneCount);
            using var input = File.OpenRead(name + ".ulac");
            using var copy = UnityScene.Export(ScenePackage.Read(input));
            var root = copy.Roots.Single();
            var restored = Observe(root, path, boneCount);
            Compare(reference, restored);
            var map = reference.positions.Select(p => Array.FindIndex(restored.positions, q => p == q)).ToArray();
            VerifySkinPose(name, asset, root.GetComponentInChildren<SkinnedMeshRenderer>(), map);
            Debug.Log("SKIN_METHOD_OK " + name);
        }
        using var bakedInput = File.OpenRead("BakeDeformed.ulac");
        using var bakedCopy = UnityScene.Export(ScenePackage.Read(bakedInput));
        const string bakedPath = "Assets/BakeDeformed.fbx";
        Compare(Observe(AssetDatabase.LoadAssetAtPath<GameObject>(bakedPath), bakedPath),
            Observe(bakedCopy.Roots.Single(), "BakeDeformed.ulac"));
        foreach (var kind in new[] { "Joined", "Filtered", "DifferentSkin", "DifferentShape", "ShapeInside", "ShapeOutside", "Converge", "Diverge",
            "LaterSplit", "EarlySplit", "NormalSplit", "Inbetween" })
        {
            string path = $"Assets/Flex{kind}.fbx";
            var reference = Observe(AssetDatabase.LoadAssetAtPath<GameObject>(path), path);
            int count = kind switch
            {
                "Joined" or "Filtered" => 4,
                "ShapeOutside" or "Diverge" or "LaterSplit" or "EarlySplit" or "Inbetween" => 6,
                _ => 5
            };
            if ((kind is "LaterSplit" or "EarlySplit" or "NormalSplit") && reference.blendShapes.Length != 2)
                throw new InvalidDataException($"Expected two shapes in {path}.");
            if (kind == "Inbetween" && !reference.blendShapes.Single().frames.Select(f => f.weight).SequenceEqual(new[] { 50f, 100f }))
                throw new InvalidDataException("Expected two progressive shape frames.");
            if (reference.positions.Length != count)
                throw new InvalidDataException($"Unexpected reference vertex count for {kind}.");
            using var input = File.OpenRead($"Flex{kind}.ulac");
            using var copy = UnityScene.Export(ScenePackage.Read(input));
            Compare(reference, Observe(copy.Roots.Single(), path));
        }
        // Compare the imported mesh directly with the package, including the order
        // of the two distinct deltas irrespective of their weights.
        foreach (var kind in new[] { "EqualWeights", "ReverseWeights" })
        using (var input = File.OpenRead($"Flex{kind}.ulac"))
        {
            string path = $"Assets/Flex{kind}.fbx";
            var shape = Observe(AssetDatabase.LoadAssetAtPath<GameObject>(path), path).blendShapes.Single();
            var frames = ScenePackage.Read(input).Nodes.Single(n => n.Deformation != null).Deformation.Frames;
            if (shape.frames.Length != 2 || frames.Count != 2)
                throw new InvalidDataException($"Expected two frames in {path}.");
            for (int i = 0; i < 2; i++)
            {
                var expected = shape.frames[i];
                var actual = frames[i];
                if (expected.weight != (kind == "ReverseWeights" && i == 1 ? 50 : 100) ||
                    actual.FrameWeight != expected.weight || actual.Name != shape.name ||
                    actual.NameOccurrence != 0 || actual.Weight != shape.initialWeight ||
                    Math.Abs(actual.DeltaVertices.Max(v => v.Length()) - expected.deltaVertices.Max(v => v.magnitude)) > 1e-6f)
                    throw new InvalidDataException($"Unexpected blend shape frame {i} in {path}.");
            }
        }
        using (var input = File.OpenRead("Separate.ulac"))
        using (var copy = UnityScene.Export(ScenePackage.Read(input)))
        {
            var source = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Separate.fbx");
            foreach (var model in new[] { source, copy.Roots.Single() })
            {
                var mesh = model.GetComponentInChildren<SkinnedMeshRenderer>().sharedMesh;
                if (mesh.vertexCount != 5 || mesh.vertices.Distinct().Count() != 4 ||
                    mesh.triangles.Distinct().Count() != 5)
                    throw new InvalidDataException("Expected separate control points with weld disabled.");
            }
        }
        foreach (string name in new[] { "EdgeStatic", "EdgeSkin", "EdgeTiny", "EdgeShape" })
        {
            var mesh = AssetDatabase.LoadAllAssetsAtPath($"Assets/{name}.fbx").OfType<Mesh>().Single();
            using var input = File.OpenRead(name + ".ulac");
            var restored = ScenePackage.Read(input).Meshes.Values.Single();
            int count = name == "EdgeStatic" || name == "EdgeTiny" ? 9 : 12;
            if (mesh.triangles.Length != count || restored.Triangles.Count != count)
                throw new InvalidDataException(name + " lost a deformable face or kept a collapsed edge.");
        }
        foreach (string name in new[] { "ShapeFallback", "ShapeWeights", "ShapeNamedWeights",
            "ShapeWeightsOld", "ShapeWeightsNew", "ShapeWeightsOff", "ShapeWeightsOn" })
        {
            string path = $"Assets/{name}.fbx";
            using var input = File.OpenRead(name + ".ulac");
            using var copy = UnityScene.Export(ScenePackage.Read(input));
            Compare(Observe(AssetDatabase.LoadAssetAtPath<GameObject>(path), path), Observe(copy.Roots.Single(), path));
        }
        using (var input = File.OpenRead("SharedName.ulac"))
        {
            var scene = ScenePackage.Read(input);
            var frames = scene.Nodes.Single(n => n.Deformation != null).Deformation.Frames;
            if (!frames.Select(f => (f.Name, f.NameOccurrence, f.Weight))
                .SequenceEqual(new[] { ("Raise", 0, 35f), ("Raise", 1, 65f) }))
                throw new InvalidDataException("Duplicate shape channels lost identity.");
            try
            {
                using var copy = UnityScene.Export(scene);
                throw new InvalidDataException("Expected direct Mesh export to reject duplicate shape names.");
            }
            catch (NotSupportedException ex) when (ex.Message.Contains("duplicate channel names")) { }
        }
        Debug.Log("DEFORMED_WELD_OK");
        foreach (var kind in new[] { "Slide", "Out", "Split", "Authored", "Zero", "Missing", "NoTangents", "Tiny", "Above" })
        {
            string source = $"Assets/Flex{kind}.fbx";
            var reference = Observe(AssetDatabase.LoadAssetAtPath<GameObject>(source), source);
            using var input = File.OpenRead($"Flex{kind}.ulac");
            using var copy = UnityScene.Export(ScenePackage.Read(input));
            var frame = reference.blendShapes.Single().frames.Single();
            if (kind == "NoTangents" && frame.deltaTangents.Any(t => t != Vector3.zero))
                throw new InvalidDataException("Unexpected tangent change.");
            if (kind != "NoTangents" && kind != "Above" && !frame.deltaTangents.Any(t => t.magnitude > 0.1f))
                throw new InvalidDataException($"Missing tangent change in {source}.");
            if (kind == "Above" && reference.positions.Length != 4)
                throw new InvalidDataException("Expected imported normal above the zero threshold.");
            if ((kind == "Zero" || kind == "Missing" || kind == "NoTangents" || kind == "Tiny") &&
                (reference.positions.Length != 5 || frame.deltaNormals.Count(n => n.magnitude > 0.1f) != 2))
                throw new InvalidDataException("Expected two face normals at the split vertex.");
            if (kind == "Authored" && frame.deltaNormals.Count(n => n.magnitude > 0.1f) != 1)
                throw new InvalidDataException("Expected one authored shape normal offset.");
            Compare(reference, Observe(copy.Roots.Single(), source));
        }
        for (int tangent = 2; tangent <= 3; tangent++)
        for (int mode = 0; mode <= 1; mode++)
        for (int corner = 0; corner < 4; corner++)
        {
            string name = $"FlexQuad{tangent}{mode}{corner}";
            string source = $"Assets/{name}.fbx";
            var reference = Observe(AssetDatabase.LoadAssetAtPath<GameObject>(source), source);
            using var input = File.OpenRead(name + ".ulac");
            using var copy = UnityScene.Export(ScenePackage.Read(input));
            var frame = reference.blendShapes.Single().frames.Single();
            if (reference.positions.Length != 4 || reference.tangents.Length != (tangent == 2 ? 0 : 4) ||
                frame.deltaNormals.Count(n => n.magnitude > Tolerance) != (mode == 0 ? 1 : 4))
                throw new InvalidDataException($"Unexpected quad deformation in {name}.");
            Compare(reference, Observe(copy.Roots.Single(), source));
        }
        foreach (var mode in new[] { "Fixed", "Smooth", "Weighted" })
        {
            string name = "FlexNormals" + mode;
            string path = $"Assets/{name}.fbx";
            var source = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            using var input = File.OpenRead(name + ".ulac");
            using var copy = UnityScene.Export(ScenePackage.Read(input));
            var actual = copy.Roots.Single();
            var reference = Observe(source, path);
            var frame = reference.blendShapes.Single().frames.Single();
            bool fixedNormals = frame.deltaNormals.Concat(frame.deltaTangents).All(v => v == Vector3.zero);
            if (fixedNormals != (mode == "Fixed"))
                throw new InvalidDataException($"Unexpected normal policy in {name}.");
            Compare(reference, Observe(actual, path));
            var mesh = source.GetComponentInChildren<SkinnedMeshRenderer>().sharedMesh;
            var other = actual.GetComponentInChildren<SkinnedMeshRenderer>().sharedMesh;
            var positions = other.vertices;
            var normals = other.normals;
            var expected = mesh.normals;
            for (int i = 0; i < expected.Length; i++)
                if (!positions.Where((p, j) => Vector3.Distance(p, reference.positions[i]) <= Tolerance &&
                        Vector3.Distance(normals[j], expected[i]) <= Tolerance).Any())
                    throw new InvalidDataException($"Missing base normal in {name}.");
        }
        foreach (var mode in new[] { "NoNormals", "NoShapes" })
        {
            var source = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Flex{mode}.fbx");
            using var input = File.OpenRead($"Flex{mode}.ulac");
            using var copy = UnityScene.Export(ScenePackage.Read(input));
            foreach (var root in new[] { source, copy.Roots.Single() })
            {
                var mesh = root.GetComponentInChildren<SkinnedMeshRenderer>().sharedMesh;
                if (mesh.vertexCount != 5 || mesh.blendShapeCount != (mode == "NoShapes" ? 0 : 1))
                    throw new InvalidDataException($"Unexpected vertex or shape count in {mode}.");
                if (mode == "NoNormals")
                {
                    var frame = Observe(root, mode).blendShapes.Single().frames.Single();
                    if (frame.deltaNormals.Concat(frame.deltaTangents).Any(v => v != Vector3.zero) ||
                        !frame.deltaVertices.Any(v => v != Vector3.zero))
                        throw new InvalidDataException("Expected position-only blend shape.");
                }
            }
        }
        NumericChecks.Report("deformation");
        Debug.Log("DEFORMATION_OK");
    }

    private static Observation Observe(GameObject root, string path, int boneCount = 2)
    {
        if (!root) throw new InvalidDataException($"Could not load {path}.");
        var renderers = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        if (renderers.Length != 1 || !renderers[0].sharedMesh)
            throw new InvalidDataException($"Expected one skinned mesh in {path}.");

        var renderer = renderers[0];
        var mesh = renderer.sharedMesh;
        var bones = renderer.bones;
        var bindposes = mesh.bindposes;
        var weights = mesh.boneWeights;
        if (bones.Length != boneCount || bones.Any(bone => !bone) || bindposes.Length != bones.Length ||
            weights.Length != mesh.vertexCount || weights.Any(weight => weight.weight0 <= 0))
            throw new InvalidDataException($"Expected {boneCount} bones and weights for each vertex in {path}.");
        if (mesh.blendShapeCount == 0)
            throw new InvalidDataException($"Expected a blend shape in {path}.");

        var shapes = new Shape[mesh.blendShapeCount];
        for (int shape = 0; shape < shapes.Length; shape++)
        {
            var frames = new Frame[mesh.GetBlendShapeFrameCount(shape)];
            if (frames.Length == 0) throw new InvalidDataException($"Expected a blend shape frame in {path}.");
            for (int frame = 0; frame < frames.Length; frame++)
            {
                var value = new Frame
                {
                    weight = mesh.GetBlendShapeFrameWeight(shape, frame),
                    deltaVertices = new Vector3[mesh.vertexCount],
                    deltaNormals = new Vector3[mesh.vertexCount],
                    deltaTangents = new Vector3[mesh.vertexCount],
                };
                mesh.GetBlendShapeFrameVertices(shape, frame, value.deltaVertices, value.deltaNormals, value.deltaTangents);
                frames[frame] = value;
            }
            shapes[shape] = new Shape
            {
                name = mesh.GetBlendShapeName(shape),
                initialWeight = renderer.GetBlendShapeWeight(shape),
                frames = frames,
            };
        }

        return new Observation
        {
            rootName = root.name,
            rendererName = renderer.name,
            rootBoneName = renderer.rootBone ? renderer.rootBone.name : "",
            boneNames = bones.Select(bone => bone.name).ToArray(),
            bindposes = bindposes.Select(matrix => new BindPose(matrix)).ToArray(),
            boneWeights = weights.Select(weight => new VertexWeight(weight)).ToArray(),
            positions = mesh.vertices,
            tangents = mesh.tangents,
            blendShapes = shapes,
        };
    }

    private static void Compare(Observation expected, Observation actual)
    {
        CheckText(expected.rootName, actual.rootName, "root name");
        CheckText(expected.rendererName, actual.rendererName, "renderer name");
        CheckText(expected.rootBoneName, actual.rootBoneName, "root bone name");

        var actualBoneIndices = actual.boneNames.Select((name, index) => (name, index))
            .ToDictionary(bone => bone.name, bone => bone.index, StringComparer.Ordinal);
        var boneMap = new int[expected.boneNames.Length];
        if (expected.boneNames.Distinct(StringComparer.Ordinal).Count() != boneMap.Length)
            throw new InvalidDataException($"Bone names in {SourcePath} must be unique.");
        for (int bone = 0; bone < boneMap.Length; bone++)
        {
            string name = expected.boneNames[bone];
            if (!actualBoneIndices.TryGetValue(name, out int actualIndex))
                throw new InvalidDataException($"Missing bone '{name}' in {PackagePath}.");
            boneMap[bone] = actualIndex;
            var expectedPose = expected.bindposes[bone].values;
            var actualPose = actual.bindposes[actualIndex].values;
            for (int element = 0; element < expectedPose.Length; element++)
                CheckNumber(expectedPose[element], actualPose[element], $"bone '{name}' bind pose element {element}");
        }

        if (expected.positions.Length != actual.positions.Length)
            throw new InvalidDataException($"Expected {expected.positions.Length} vertices, got {actual.positions.Length}.");
        var vertexMap = new int[expected.positions.Length];
        var used = new HashSet<int>();
        for (int vertex = 0; vertex < vertexMap.Length; vertex++)
        {
            var position = expected.positions[vertex];
            var matches = Enumerable.Range(0, actual.positions.Length)
                .Where(index => Vector3.Distance(position, actual.positions[index]) <= Tolerance).ToArray();
            if (matches.Length > 1)
                matches = matches.Where(index => Enumerable.Range(0, boneMap.Length).All(bone =>
                    Mathf.Abs(WeightForBone(expected.boneWeights[vertex], bone, boneMap.Length) -
                        WeightForBone(actual.boneWeights[index], boneMap[bone], boneMap.Length)) <= Tolerance) &&
                    expected.blendShapes.All(shape =>
                    {
                        var other = actual.blendShapes.Single(s => s.name == shape.name);
                        return shape.frames.Zip(other.frames, (a, b) =>
                            Vector3.Distance(a.deltaVertices[vertex], b.deltaVertices[index]) <= Tolerance &&
                            Vector3.Distance(a.deltaNormals[vertex], b.deltaNormals[index]) <= Tolerance &&
                            Vector3.Distance(a.deltaTangents[vertex], b.deltaTangents[index]) <= Tolerance).All(x => x);
                    })).ToArray();
            if (matches.Length != 1 || !used.Add(matches[0]))
                throw new InvalidDataException($"No unique matching vertex for base position {position}.");
            int actualIndex = vertexMap[vertex] = matches[0];
            if (expected.tangents.Length != actual.tangents.Length ||
                (expected.tangents.Length > 0 && Vector4.Distance(expected.tangents[vertex], actual.tangents[actualIndex]) > Tolerance))
                throw new InvalidDataException($"Base tangent mismatch on {expected.rootName} vertex {vertex}.");
            for (int bone = 0; bone < boneMap.Length; bone++)
                CheckNumber(WeightForBone(expected.boneWeights[vertex], bone, boneMap.Length),
                    WeightForBone(actual.boneWeights[actualIndex], boneMap[bone], boneMap.Length),
                    $"vertex {vertex} influence from bone '{expected.boneNames[bone]}'");
        }

        if (expected.blendShapes.Length != actual.blendShapes.Length)
            throw new InvalidDataException($"Expected {expected.blendShapes.Length} blend shapes, got {actual.blendShapes.Length}.");
        var actualShapes = actual.blendShapes.ToDictionary(shape => shape.name, StringComparer.Ordinal);
        var expectedShapes = expected.blendShapes.ToDictionary(shape => shape.name, StringComparer.Ordinal);
        foreach (var shape in expectedShapes.Values)
        {
            if (!actualShapes.TryGetValue(shape.name, out var actualShape))
                throw new InvalidDataException($"Missing blend shape '{shape.name}' in {PackagePath}.");
            CheckNumber(shape.initialWeight, actualShape.initialWeight, $"blend shape '{shape.name}' initial weight");
            if (shape.frames.Length != actualShape.frames.Length)
                throw new InvalidDataException($"Blend shape '{shape.name}' frame count differs.");
            for (int frame = 0; frame < shape.frames.Length; frame++)
            {
                var expectedFrame = shape.frames[frame];
                var actualFrame = actualShape.frames[frame];
                string description = $"blend shape '{shape.name}' frame {frame}";
                CheckNumber(expectedFrame.weight, actualFrame.weight, description + " weight");
                for (int vertex = 0; vertex < vertexMap.Length; vertex++)
                {
                    int actualIndex = vertexMap[vertex];
                    string location = $"{description}, vertex {vertex}";
                    CheckVector(expectedFrame.deltaVertices[vertex], actualFrame.deltaVertices[actualIndex], location + " position delta");
                    CheckVector(expectedFrame.deltaNormals[vertex], actualFrame.deltaNormals[actualIndex], location + " normal delta");
                    CheckVector(expectedFrame.deltaTangents[vertex], actualFrame.deltaTangents[actualIndex], location + " tangent delta");
                }
            }
        }
    }

    private static float WeightForBone(VertexWeight weights, int bone, int boneCount)
    {
        float total = 0;
        for (int i = 0; i < weights.weights.Length; i++)
        {
            float weight = weights.weights[i];
            int index = weights.indices[i];
            if (!(weight >= 0 && weight <= 1) || (weight > 0 && (uint)index >= (uint)boneCount))
                throw new InvalidDataException($"Invalid influence with bone index {index} and weight {weight}.");
            if (index == bone) total += weight;
        }
        return total;
    }

    private static void CheckText(string expected, string actual, string field)
    {
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
            throw new InvalidDataException($"Mismatched {field}: expected '{expected}', got '{actual}'.");
    }

    private static void CheckNumber(float expected, float actual, string field)
    {
        if (NumericChecks.Differs(Mathf.Abs(expected - actual), Tolerance))
            throw new InvalidDataException($"Mismatched {field}: expected {expected}, got {actual}.");
    }

    private static void CheckVector(Vector3 expected, Vector3 actual, string field)
    {
        if (NumericChecks.Differs(Vector3.Distance(expected, actual), Tolerance))
            throw new InvalidDataException($"Mismatched {field}: expected {expected}, got {actual}.");
    }
}
