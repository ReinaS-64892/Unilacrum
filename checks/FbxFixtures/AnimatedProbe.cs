// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.IO;
using System.Linq;
using Unilacrum;
using Unilacrum.Unity;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

public static class AnimatedProbe
{
    private const string SourcePath = "Assets/Animated.fbx";
    private const float TransformTolerance = 0.0001f;
    private const float RotationTolerance = 0.05f;
    private const float WeightTolerance = 0.001f;

    // The imported model can contain duplicate names that Mesh.AddBlendShapeFrame
    // cannot construct. Compare the abstract binding directly to a sampled clone.
    public static void VerifySharedShapes()
    {
        foreach (string mode in new[] { "Both", "Reverse", "First", "Second" })
        {
            string path = $"Assets/Shared{mode}.fbx";
            var source = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var clip = AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>()
                .Single(a => !a.name.StartsWith("__preview__", StringComparison.Ordinal));
            using var input = File.OpenRead($"Shared{mode}.ulac");
            var scene = ScenePackage.Read(input);
            var animation = scene.Animations.Single();
            int count = mode is "First" or "Second" ? 1 : 2;
            var bindings = AnimationUtility.GetCurveBindings(clip).Where(b => b.propertyName == "blendShape.Raise").ToArray();
            if (bindings.Length != count || animation.BlendShapes.Count != count)
                throw new InvalidDataException($"Missing shared bindings in {mode}.");
            var effective = animation.EffectiveBlendShapes.Single();
            var frames = scene.Nodes.Single(n => n.Id == effective.NodeId).Deformation.Frames;
            if (effective.NameOccurrence != (mode == "First" ? 0 : 1) || effective.ShapeName != "Raise")
                throw new InvalidDataException($"Unexpected active shape in {mode}.");
            var instance = UnityEngine.Object.Instantiate(source);
            try
            {
                var renderer = instance.GetComponentInChildren<SkinnedMeshRenderer>();
                if (renderer.sharedMesh.GetBlendShapeIndex(effective.ShapeName) != 0)
                    throw new InvalidDataException("Expected name lookup to resolve the first shape.");
                for (int i = 0; i <= 60; i++)
                {
                    float time = i / 60f;
                    clip.SampleAnimation(instance, time);
                    foreach (var track in animation.BlendShapes)
                    {
                        float authored = track.NameOccurrence == 0 ? 10 + time * 20 : 20 + time * 60;
                        Check(animation.Sample(track, time), authored, WeightTolerance, mode + " source");
                    }
                    Check(animation.Sample(effective, time), renderer.GetBlendShapeWeight(0), WeightTolerance, mode + " applied");
                    Check(frames[1].Weight, renderer.GetBlendShapeWeight(1), WeightTolerance, mode + " untouched");
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(instance); }
        }
        NumericChecks.Report("shared-shapes");
        Debug.Log("SHARED_SHAPES_OK");
    }

    public static void VerifyHumanPlayback(AnimationClip clip, AnimationClip rebuilt, Animator rig)
    {
        if (!rebuilt.humanMotion) throw new InvalidDataException("Humanoid bindings lost.");
        var a = Unilacrum.Editor.HumanMotionImporter.ImportPlayback(clip, rig);
        var b = Unilacrum.Editor.HumanMotionImporter.ImportPlayback(rebuilt, rig);
        if (a.SampleCount != b.SampleCount) throw new InvalidDataException("Changed playback length.");
        for (int i = 0; i < a.SampleCount; i++)
        {
            var left = a.HumanMotion.RootMotion[i];
            var right = b.HumanMotion.RootMotion[i];
            Check(System.Numerics.Vector3.Distance(left.Position, right.Position), 0, TransformTolerance, "rebuilt human root");
            Check(Math.Abs(System.Numerics.Quaternion.Dot(left.Rotation, right.Rotation)), 1, TransformTolerance, "rebuilt human turn");
            var x = a.HumanMotion.Samples[i];
            var y = b.HumanMotion.Samples[i];
            Check(System.Numerics.Vector3.Distance(x.BodyPosition, y.BodyPosition), 0, TransformTolerance, "rebuilt body");
            Check(Math.Abs(System.Numerics.Quaternion.Dot(x.BodyRotation, y.BodyRotation)), 1, TransformTolerance, "rebuilt body turn");
            for (int j = 0; j < x.Muscles.Count; j++)
                Check(x.Muscles[j], y.Muscles[j], TransformTolerance, "rebuilt muscle");
        }
    }

    private static void VerifyClipSettings()
    {
        foreach (string model in new[] { "LoopArm", "Heading", "HumanMirror" })
        foreach (var clip in Clips("Assets/" + model + ".fbx"))
        {
            var expected = AnimationUtility.GetAnimationClipSettings(clip);
            var scene = new SceneDocument();
            scene.AddNode("root", "Root");
            scene.AddAnimation(Unilacrum.Editor.AnimationCurveImporter.Import(clip));
            using var bytes = new MemoryStream();
            ScenePackage.Write(bytes, scene);
            bytes.Position = 0;
            var saved = ScenePackage.Read(bytes).Animations.Single();
            var avatar = AssetDatabase.LoadAssetAtPath<Avatar>("Assets/Human.fbx");
            var rebuilt = Unilacrum.Editor.AnimationClipExporter.Create(saved, _ => avatar);
            try
            {
                var actual = AnimationUtility.GetAnimationClipSettings(rebuilt);
                if (actual.loopTime != expected.loopTime || actual.loopBlend != expected.loopBlend ||
                    actual.cycleOffset != expected.cycleOffset || actual.mirror != expected.mirror ||
                    actual.heightFromFeet != expected.heightFromFeet ||
                    actual.loopBlendOrientation != expected.loopBlendOrientation ||
                    actual.loopBlendPositionY != expected.loopBlendPositionY ||
                    actual.loopBlendPositionXZ != expected.loopBlendPositionXZ ||
                    actual.keepOriginalOrientation != expected.keepOriginalOrientation ||
                    actual.keepOriginalPositionY != expected.keepOriginalPositionY ||
                    actual.keepOriginalPositionXZ != expected.keepOriginalPositionXZ ||
                    actual.level != expected.level || actual.orientationOffsetY != expected.orientationOffsetY)
                    throw new InvalidDataException($"Rebuilt settings differ for {model}/{clip.name}.");
                if (model == "HumanMirror")
                {
                    var rig = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/HumanMirror.fbx").GetComponent<Animator>();
                    VerifyHumanPlayback(clip, rebuilt, rig);
                    using var input = File.OpenRead("HumanMirror.ulac");
                    var fromFbx = ScenePackage.Read(input).Animations.Single();
                    if (!expected.mirror || !expected.heightFromFeet || !fromFbx.RootSettings.Mirror ||
                        !fromFbx.RootSettings.HeightFromFeet || fromFbx.CycleOffset != .25f)
                        throw new InvalidDataException("Missing mirror or foot height setting.");
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(rebuilt); }
        }
        Debug.Log("CLIP_SETTINGS_OK");
    }

    private static void VerifyClipExport(AnimationClip original, SceneAnimation saved)
    {
        var rebuilt = Unilacrum.Editor.AnimationClipExporter.Create(saved);
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(SourcePath);
        var source = UnityEngine.Object.Instantiate(model);
        var target = UnityEngine.Object.Instantiate(model);
        try
        {
            if (rebuilt.length != original.length || rebuilt.frameRate != original.frameRate ||
                rebuilt.isLooping != original.isLooping || rebuilt.name != original.name)
                throw new InvalidDataException("Rebuilt clip settings differ.");
            var copy = Unilacrum.Editor.AnimationCurveImporter.Read(rebuilt);
            foreach (var binding in saved.ImportedCurves)
            {
                var matching = copy.Single(b => b.Path == binding.Path && b.ComponentType == binding.ComponentType &&
                    b.Curve.Name == binding.Curve.Name);
                if (!matching.Curve.Keys.Select(k => k.TangentMode).SequenceEqual(binding.Curve.Keys.Select(k => k.TangentMode)))
                    throw new InvalidDataException("Changed tangent modes " + binding.Curve.Name);
            }
            var (a, left, li) = FindTargets(source);
            var (b, right, ri) = FindTargets(target);
            foreach (float time in new[] { 0f, .173f, .451f, .893f, 1f })
            {
                original.SampleAnimation(source, time);
                rebuilt.SampleAnimation(target, time);
                Check(Vector3.Distance(a.localPosition, b.localPosition), 0, TransformTolerance, "rebuilt position");
                Check(Quaternion.Angle(a.localRotation, b.localRotation), 0, RotationTolerance, "rebuilt rotation");
                Check(Vector3.Distance(a.localScale, b.localScale), 0, TransformTolerance, "rebuilt scale");
                Check(left.GetBlendShapeWeight(li), right.GetBlendShapeWeight(ri), WeightTolerance, "rebuilt shape");
            }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(source);
            UnityEngine.Object.DestroyImmediate(target);
            UnityEngine.Object.DestroyImmediate(rebuilt);
        }
        Debug.Log("CLIP_EXPORT_OK");
    }

    private static void VerifyImportedCurves(AnimationClip clip)
    {
        using var stream = File.OpenRead("Animated.ulac");
        var scene = ScenePackage.Read(stream);
        Unilacrum.Editor.AnimationCurveImporter.Attach(scene, 0, clip);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        var restored = ScenePackage.Read(bytes).Animations.Single();
        var bindings = AnimationUtility.GetCurveBindings(clip);
        if (!bindings.Any(b => b.type == typeof(Transform)) ||
            !bindings.Any(b => b.type == typeof(SkinnedMeshRenderer)) ||
            bindings.Length != restored.ImportedCurves.Count || restored.BlendShapes.Count != 1)
            throw new InvalidDataException("Imported curve set differs.");
        for (int i = 0; i < bindings.Length; i++)
        {
            var binding = bindings[i];
            var stored = restored.ImportedCurves[i];
            var original = AnimationUtility.GetEditorCurve(clip, binding);
            if (stored.Path != binding.path || stored.ComponentType != binding.type.FullName ||
                stored.Curve.Name != binding.propertyName || stored.Discrete != binding.isDiscreteCurve ||
                stored.Curve.Keys.Count != original.length)
                throw new InvalidDataException($"Imported binding differs at {i}.");
            for (int k = 0; k < original.length; k++)
            {
                var key = original[k];
                var copy = stored.Curve.Keys[k];
                if (key.time != copy.Time || key.value != copy.Value || key.inTangent != copy.InSlope ||
                    key.outTangent != copy.OutSlope || key.inWeight != copy.InWeight ||
                    key.outWeight != copy.OutWeight || (int)key.weightedMode != (int)copy.Weights)
                    throw new InvalidDataException($"Imported key differs at {i}/{k}.");
            }
            foreach (float time in new[] { 0f, .173f, .451f, .893f, 1f })
                Check(stored.Curve.Evaluate(time), original.Evaluate(time), .0001f, binding.propertyName);
        }
        VerifyClipExport(clip, restored);
        Debug.Log("IMPORTED_CURVES_OK");
    }

    private static void CheckClipBounds(string name, SceneAnimation slice, AnimationClip clip)
    {
        // Keyframe reduction on a 180-degree turn moves the extrema by about 0.2 mm.
        const float boundsTolerance = .0005f;
        var box = slice.LocalBounds;
        static Vector3 V(System.Numerics.Vector3 v) => new Vector3(v.X, v.Y, v.Z);
        Check(Vector3.Distance(V(box.Center), clip.localBounds.center), 0, boundsTolerance, name + " clip center");
        Check(Vector3.Distance(V(box.Extents), clip.localBounds.extents), 0, boundsTolerance, name + " clip extents");
    }

    private static void VerifyLegacyPlayers()
    {
        var names = Enumerable.Range(0, 7).SelectMany(i => Enumerable.Range(0, 5).Select(j => $"LegacyRig{i}{j}"));
        foreach (var name in names.Concat(Enumerable.Range(0, 7).Select(i => $"LegacyBounds{i}"))
            .Concat(Enumerable.Range(0, 16).Select(i => $"LegacySkin{i}"))
            .Concat(Enumerable.Range(0, 20).Select(i => $"LegacyPair{i}"))
            .Concat(new[] { "CheckAnimated", "CheckSample", "CheckLightOnly" }))
        {
            var root = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/" + name + ".fbx");
            var originals = root.GetComponentsInChildren<Animation>(true);
            if (name == "CheckLightOnly" && root.GetComponentInChildren<Renderer>(true))
                throw new InvalidDataException("Unexpected renderer in the light-only model.");
            using var input = File.OpenRead(name + ".ulac");
            var scene = ScenePackage.Read(input);
            var nodes = scene.Nodes.Where(n => n.LegacyPlayer != null).ToArray();
            if (nodes.Length != originals.Length || scene.Animations.Count != originals.Sum(a => a.GetClipCount()))
                throw new InvalidDataException(name + " incorrect Legacy player or clip count");
            foreach (var node in nodes)
            {
                var player = originals.Single(a => a.name == node.Name);
                var indices = node.LegacyPlayer.Clips;
                if (indices.Count != player.GetClipCount()) throw new InvalidDataException(name + " clips on " + node.Name);
                foreach (int i in indices)
                {
                    var clip = player.GetClip(scene.Animations[i].Name);
                    CheckClipBounds(name, scene.Animations[i], clip);
                    if (name == "LegacyBounds5")
                    {
                        var binding = AnimationUtility.GetCurveBindings(clip).Single(b => b.propertyName == "m_LocalPosition.y");
                        var y = AnimationUtility.GetEditorCurve(clip, binding).Evaluate(0);
                        foreach (var sample in scene.Animations[i].Transforms.Single().Samples)
                            Check(sample.Position.Y, y, TransformTolerance, "unkeyed Tip translation");
                    }
                    Unilacrum.Editor.AnimationCurveImporter.Attach(scene, i, clip);
                }
            }
            using var bytes = new MemoryStream();
            ScenePackage.Write(bytes, scene);
            bytes.Position = 0;
            var saved = ScenePackage.Read(bytes);
            using var result = UnityScene.Export(saved);
            var clips = Unilacrum.Editor.AnimationClipExporter.CreateAll(saved.Animations, out var previews);
            try
            {
                result.BindLegacyClips(clips);
                var model = result.Roots.Single();
                if (root.GetComponentsInChildren<Renderer>(true).Length != model.GetComponentsInChildren<Renderer>(true).Length ||
                    root.GetComponentsInChildren<MeshFilter>(true).Length != model.GetComponentsInChildren<MeshFilter>(true).Length)
                    throw new InvalidDataException(name + " Legacy renderer or filter count");
                foreach (var skin in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    var rebuilt = model.GetComponentsInChildren<SkinnedMeshRenderer>(true).Single(r => r.name == skin.name);
                    if (rebuilt.rootBone?.name != skin.rootBone?.name || rebuilt.updateWhenOffscreen != skin.updateWhenOffscreen ||
                        !rebuilt.bones.Select(b => b.name).SequenceEqual(skin.bones.Select(b => b.name)))
                        throw new InvalidDataException(name + " Legacy skin settings");
                    Check(Vector3.Distance(skin.localBounds.center, rebuilt.localBounds.center), 0, .0005f, name + " skin center");
                    Check(Vector3.Distance(skin.localBounds.extents, rebuilt.localBounds.extents), 0, .0005f, name + " skin extents");
                }
                foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
                {
                    var mesh = filter.sharedMesh;
                    var target = model.GetComponentsInChildren<MeshFilter>(true).Single(f => f.name == filter.name);
                    if (filter.GetComponent<SkinnedMeshRenderer>())
                    {
                        if (!target.GetComponent<SkinnedMeshRenderer>() || target.GetComponent<MeshRenderer>() ||
                            mesh.bounds != target.sharedMesh.bounds || mesh.name != target.sharedMesh.name)
                            throw new InvalidDataException(name + " retained MeshFilter");
                    }
                    if (mesh.blendShapeCount == 0) continue;
                    var copyMesh = target.sharedMesh;
                    if (!target.GetComponent<MeshRenderer>() || target.GetComponent<SkinnedMeshRenderer>() ||
                        copyMesh.bindposeCount != 0 || copyMesh.blendShapeCount != mesh.blendShapeCount ||
                        copyMesh.GetBlendShapeName(0) != mesh.GetBlendShapeName(0) || copyMesh.bounds != mesh.bounds)
                        throw new InvalidDataException(name + " Legacy static blend shapes");
                }
                foreach (var node in nodes)
                {
                    var original = originals.Single(a => a.name == node.Name);
                    var copy = result.IdMap[node.Id].GetComponent<Animation>();
                    if (!copy || copy.playAutomatically != original.playAutomatically || copy.cullingType != original.cullingType ||
                        copy.GetClipCount() != original.GetClipCount() || copy.clip?.name != original.clip?.name)
                        throw new InvalidDataException(name + " Legacy settings on " + node.Name);
                    foreach (AnimationState state in original)
                    {
                        var rebuilt = copy.GetClip(state.clip.name);
                        if (!rebuilt || state.clip.localBounds != rebuilt.localBounds || !AnimationUtility.GetCurveBindings(state.clip).ToHashSet()
                            .SetEquals(AnimationUtility.GetCurveBindings(rebuilt)))
                            throw new InvalidDataException(name + " Legacy bindings on " + node.Name);
                    }
                }
            }
            finally
            {
                foreach (var clip in clips.Concat(previews)) UnityEngine.Object.DestroyImmediate(clip);
            }
        }
        Debug.Log("LEGACY_PLAYERS_OK");
    }

    private static void VerifyLegacyPlayback()
    {
        foreach (var name in new[] { "OldClip0", "OldClip1", "OldClip2", "OldClip4", "OldClip8", "OldSplit1", "OldSplit2" })
        {
            var path = "Assets/" + name + ".fbx";
            var source = AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponent<Animation>();
            var originals = Clips(path);
            using var input = File.OpenRead(name + ".ulac");
            var scene = ScenePackage.Read(input);
            if (scene.Animations.Count != originals.Length) throw new InvalidDataException(name + " clip count");
            for (int i = 0; i < scene.Animations.Count; i++)
            {
                var slice = scene.Animations[i];
                var clip = originals.Single(c => c.name == slice.Name);
                var direct = Unilacrum.Editor.AnimationCurveImporter.Import(clip);
                CheckClipBounds(name + "/" + slice.Name, slice, clip);
                foreach (var item in new[] { slice, direct })
                    if (item.Legacy != clip.legacy || (WrapMode)item.WrapMode != clip.wrapMode || item.LoopTime != clip.isLooping)
                        throw new InvalidDataException(name + " playback mode " + slice.Name);
                Unilacrum.Editor.AnimationCurveImporter.Attach(scene, i, clip);
            }
            using var bytes = new MemoryStream();
            ScenePackage.Write(bytes, scene);
            bytes.Position = 0;
            var saved = ScenePackage.Read(bytes);
            using var model = UnityScene.Export(saved);
            var copies = Unilacrum.Editor.AnimationClipExporter.CreateAll(saved.Animations, out var previews);
            try
            {
                foreach (var copy in copies)
                    if (copy.localBounds != originals.Single(c => c.name == copy.name).localBounds)
                        throw new InvalidDataException(name + " changed Legacy clip bounds");
                var player = source ? UnityScene.AttachLegacyAnimation(model.Roots.Single(), copies) : null;
                if (source && (player.clip.name != source.clip.name || player.cullingType != source.cullingType ||
                    player.playAutomatically != source.playAutomatically || player.GetClipCount() != source.GetClipCount()))
                    throw new InvalidDataException(name + " Legacy component");
                if (name == "OldClip2" || name == "OldClip4")
                {
                    var state = player[player.clip.name];
                    state.enabled = true;
                    state.weight = 1;
                    var (arm, skin, shape) = FindTargets(model.Roots.Single());
                    foreach (float time in new[] { 1.2f, 1.8f, 2.4f })
                    {
                        state.time = time;
                        player.Sample();
                        var position = arm.localPosition;
                        var weight = skin.GetBlendShapeWeight(shape);
                        model.SamplePlayback(saved.Animations[0], time);
                        Check(Vector3.Distance(arm.localPosition, position), 0, TransformTolerance, name + " wrapped position");
                        Check(skin.GetBlendShapeWeight(shape), weight, WeightTolerance, name + " wrapped weight");
                    }
                }
                foreach (var copy in copies)
                {
                    var clip = originals.Single(c => c.name == copy.name);
                    if (copy.legacy != clip.legacy || copy.wrapMode != clip.wrapMode || copy.length != clip.length ||
                        copy.isLooping != clip.isLooping || player && player.GetClip(copy.name) != copy)
                        throw new InvalidDataException(name + " rebuilt playback " + copy.name);
                }
            }
            finally
            {
                foreach (var clip in copies.Concat(previews)) UnityEngine.Object.DestroyImmediate(clip);
            }
        }
        Debug.Log("CLIP_PLAYBACK_OK");
    }

    public static void Verify()
    {
        VerifyLegacyPlayers();
        VerifyLegacyPlayback();
        VerifySharedShapes();
        var source = AssetDatabase.LoadAssetAtPath<GameObject>(SourcePath);
        if (!source) throw new InvalidDataException($"Could not load {SourcePath}.");
        var clip = AssetDatabase.LoadAllAssetsAtPath(SourcePath).OfType<AnimationClip>()
            .Single(asset => !asset.name.StartsWith("__preview__", StringComparison.Ordinal));
        if (clip.name != "Motion") throw new InvalidDataException($"Expected Motion, got '{clip.name}'.");
        VerifyImportedCurves(clip);
        VerifyClipSettings();
        Check(clip.length, 1, TransformTolerance, "source clip duration");
        Check(clip.frameRate, 30, TransformTolerance, "source clip frame rate");

        using var stream = File.OpenRead("Animated.ulac");
        using var result = UnityScene.Export(ScenePackage.Read(stream));
        var motion = result.Animations.Single();
        if (motion.Name != clip.name) throw new InvalidDataException($"Expected {clip.name}, got '{motion.Name}'.");
        Check(motion.StartTime, 0, TransformTolerance, "clip start time");
        Check(motion.Duration, clip.length, TransformTolerance, "clip duration");
        Check(motion.FrameRate, clip.frameRate, TransformTolerance, "clip frame rate");
        if (motion.SampleCount != 31 || motion.Transforms.Count == 0 || motion.BlendShapes.Count != 1)
            throw new InvalidDataException("Expected 31 samples, transform tracks, and one blend shape track.");

        var clone = UnityEngine.Object.Instantiate(source);
        try
        {
            var (sourceArm, sourceSkin, sourceShape) = FindTargets(clone);
            var (actualArm, actualSkin, actualShape) = FindTargets(result.Roots.Single());
            clip.SampleAnimation(clone, 0);
            Vector3 startPosition = sourceArm.localPosition;
            Quaternion startRotation = sourceArm.localRotation;
            Vector3 startScale = sourceArm.localScale;
            foreach (float time in new[] { 0f, 0.25f, 0.5f, 0.75f, 1f })
            {
                clip.SampleAnimation(clone, time);
                result.SampleAnimation(motion, time);
                string sample = $"at {time} s";
                float sourceWeight = sourceSkin.GetBlendShapeWeight(sourceShape);
                Check(Mathf.Abs(sourceArm.localPosition.x - startPosition.x), time, TransformTolerance, $"source Arm X travel {sample}");
                Check(Quaternion.Angle(startRotation, sourceArm.localRotation), 30 * time, RotationTolerance, $"source Arm rotation {sample}");
                Check(sourceArm.localScale.y - startScale.y, time, TransformTolerance, $"source Arm Y scale change {sample}");
                Check(sourceWeight, 100 * time, WeightTolerance, $"source Raise weight {sample}");
                Check(Vector3.Distance(sourceArm.localPosition, actualArm.localPosition), 0, TransformTolerance, $"Arm position {sample}");
                Check(Quaternion.Angle(sourceArm.localRotation, actualArm.localRotation), 0, RotationTolerance, $"Arm rotation {sample}");
                Check(Vector3.Distance(sourceArm.localScale, actualArm.localScale), 0, TransformTolerance, $"Arm scale {sample}");
                Check(actualSkin.GetBlendShapeWeight(actualShape), sourceWeight, WeightTolerance, $"Raise weight {sample}");
            }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(clone);
        }
        VerifyTrackSelection("EmptyTake", 0);
        VerifyTrackSelection("Constant", 1);
        VerifySplit();
        NumericChecks.Report("animation");
        VerifyAdditive();
        VerifyHumanShape();
        VerifyHumanAdditive(false);
        VerifyHumanAdditive(true);
        VerifyPlayback();
        VerifyMotion();
        VerifyCurves();
        VerifyMasks();
        VerifyEvents();
        foreach (string asset in new[] { "BlinkThree", "BlinkRise", "BlinkFraction", "BlinkDark", "BlinkSkin", "BlinkParent" })
            VerifyVisibility(asset, true);
        VerifyVisibility("BlinkIndependent", false);
        VerifyVisibility("BlinkIgnored", false);
        NumericChecks.Report("visibility");
        VerifyZMotion("ZMotion");
        VerifyZMotion("BakeZMotion");
        VerifyProjection("Projection");
        VerifyProjection("ProjectionRaw");
        VerifyProjection("ProjectionFine");
        VerifyProperties("MotionLamp");
        VerifyProperties("AttrMotionLamp");
        VerifyProperties("AttrMotionCam");
        VerifyProperties("AttrReverseLamp");
        VerifyProperties("AttrReverseCam");
        VerifyTrackSelection("AttrIdleCam", 0);
        VerifyTrackSelection("AttrIdleLamp", 0);
        VerifyProperties("MotionColors");
        VerifyProperties("MotionCam");
        VerifyProperties("Aimed5");
        VerifyProperties("Aimed6");
        VerifyProperties("Aimed7");
        VerifyConstraintMotion();
        VerifyCustomProperties();
        VerifyMaterialMotion();
        VerifyProperties("MotionSensor");
        Debug.Log("ANIMATION_OK");
    }
    public static void VerifyNames()
    {
        for (int kind = 0; kind < 8; kind++)
        for (int strategy = 0; strategy < 4; strategy++)
        foreach (string suffix in new[] { "", ".assimp" })
        {
            string name = $"NodeNames{kind}{strategy}";
            var source = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/{name}.fbx");
            using var input = File.OpenRead(name + suffix + ".ulac");
            using var result = UnityScene.Export(ScenePackage.Read(input));
            CompareChildren(source.transform, result.Roots.Single().transform, name + suffix);
        }

        const string path = "Assets/NamedMotion.fbx";
        var clip = Clips(path).Single();
        using var stream = File.OpenRead("NamedMotion.ulac");
        using var motion = UnityScene.Export(ScenePackage.Read(stream));
        var clone = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path));
        try
        {
            if (!AnimationUtility.GetCurveBindings(clip).Any(binding => binding.path == "Arm 2"))
                throw new InvalidDataException("Missing renamed Arm binding.");
            foreach (float time in new[] { 0f, .5f, 1f })
            {
                clip.SampleAnimation(clone, time);
                motion.SampleAnimation(motion.Animations.Single(), time);
                CompareChildren(clone.transform, motion.Roots.Single().transform, $"NamedMotion {time}");
            }
        }
        finally { UnityEngine.Object.DestroyImmediate(clone); }
        Debug.Log("FBX_NAMES_OK");
    }

    private static void CompareChildren(Transform source, Transform actual, string path)
    {
        if (source.childCount != actual.childCount)
            throw new InvalidDataException($"{path} child count {source.childCount} != {actual.childCount}");
        for (int i = 0; i < source.childCount; i++)
        {
            var a = source.GetChild(i);
            var b = actual.GetChild(i);
            if (a.name != b.name)
                throw new InvalidDataException($"{path}[{i}] '{a.name}' != '{b.name}'");
            string child = path + "/" + a.name;
            Check(Vector3.Distance(a.localPosition, b.localPosition), 0, TransformTolerance, child + " position");
            Check(Vector3.Distance(a.localScale, b.localScale), 0, TransformTolerance, child + " scale");
            Check(Quaternion.Angle(a.localRotation, b.localRotation), 0, RotationTolerance, child + " rotation");
            CompareChildren(a, b, child);
        }
    }


    private static void VerifyZMotion(string name)
    {
        string path = $"Assets/{name}.fbx";
        var clip = Clips(path).Single();
        using var stream = File.OpenRead(name + ".ulac");
        using var result = UnityScene.Export(ScenePackage.Read(stream));
        var clone = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path));
        var sourceMesh = new Mesh();
        var actualMesh = new Mesh();
        try
        {
            var root = result.Roots.Single();
            var source = clone.GetComponentInChildren<SkinnedMeshRenderer>();
            var actual = root.GetComponentInChildren<SkinnedMeshRenderer>();
            foreach (float time in new[] { 0f, .25f, .5f, .75f, 1f })
            {
                clip.SampleAnimation(clone, time);
                result.SampleAnimation(result.Animations.Single(), time);
                Check(Vector3.Distance(clone.transform.position, root.transform.position), 0, TransformTolerance, "Z-up root position");
                Check(Quaternion.Angle(clone.transform.rotation, root.transform.rotation), 0, RotationTolerance, "Z-up root rotation");
                Check(Vector3.Distance(clone.transform.localScale, root.transform.localScale), 0, TransformTolerance, "Z-up root scale");
                source.BakeMesh(sourceMesh);
                actual.BakeMesh(actualMesh);
                if (sourceMesh.vertexCount != actualMesh.vertexCount || sourceMesh.vertexCount == 0)
                    throw new InvalidDataException("Z-up skinned vertex count mismatch.");
                var vertices = actualMesh.vertices.Select(v => actual.transform.TransformPoint(v)).ToList();
                foreach (var v in sourceMesh.vertices)
                {
                    Vector3 point = source.transform.TransformPoint(v);
                    int match = vertices.FindIndex(p => Vector3.Distance(point, p) <= TransformTolerance);
                    if (match < 0) throw new InvalidDataException($"Z-up skinned position mismatch at {time}.");
                    Check(Vector3.Distance(point, vertices[match]), 0, TransformTolerance, "Z-up world position");
                    vertices.RemoveAt(match);
                }
            }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(sourceMesh);
            UnityEngine.Object.DestroyImmediate(actualMesh);
            UnityEngine.Object.DestroyImmediate(clone);
        }
        NumericChecks.Report(name);
    }

    private static void VerifyProjection(string asset)
    {
        string path = $"Assets/{asset}.fbx";
        var clip = Clips(path).Single();
        using var stream = File.OpenRead(asset + ".ulac");
        using var result = UnityScene.Export(ScenePackage.Read(stream));
        var motion = result.Animations.Single();
        var bindings = AnimationUtility.GetCurveBindings(clip);
        if (motion.Properties.Count != 3 || bindings.Length != motion.Properties.Count)
            throw new InvalidDataException($"{asset} expected three camera channels.");
        var clone = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path));
        try
        {
            foreach (var track in motion.Properties)
            {
                var target = result.IdMap[track.NodeId].GetComponent<Camera>();
                var original = clone.transform.Find(target.name).GetComponent<Camera>();
                var binding = bindings.Single(b => b.path == target.name && b.type == typeof(Camera));
                var curve = AnimationUtility.GetEditorCurve(clip, binding);
                if (!curve.keys.Select(key => Mathf.RoundToInt(key.time * clip.frameRate)).SequenceEqual(track.Frames))
                    throw new InvalidDataException($"{asset}/{target.name} expected frames {string.Join(",", curve.keys.Select(k => Mathf.RoundToInt(k.time * clip.frameRate)))}, got {string.Join(",", track.Frames)}.");
                for (int i = 0; i <= 120; i++)
                {
                    float t = i / 120f;
                    clip.SampleAnimation(clone, t);
                    result.SampleAnimation(motion, t);
                    string label = $"{asset}/{target.name} at {t}";
                    Check(motion.Sample(track, t), curve.Evaluate(t), TransformTolerance, label);
                    Check(target.fieldOfView, original.fieldOfView, TransformTolerance, label);
                    Check(target.orthographicSize, original.orthographicSize, TransformTolerance, label);
                }
            }
        }
        finally { UnityEngine.Object.DestroyImmediate(clone); }
        NumericChecks.Report(asset);
    }

    private static void VerifyMaterialMotion()
    {
        var names = Enumerable.Range(0, 9).Select(i => "MaterialMotion" + i)
            .Concat(Enumerable.Range(0, 24).Select(i => "OneMat" + i))
            .Concat(Enumerable.Range(0, 16).Select(i => "MultiMotion" + i));
        foreach (var name in names)
        {
            string path = "Assets/" + name + ".fbx";
            var clips = Clips(path);
            using var stream = File.OpenRead(name + ".ulac");
            using var result = UnityScene.Export(ScenePackage.Read(stream));
            if (clips.Length != result.Animations.Count)
                throw new InvalidDataException($"{name} clip count {clips.Length} vs {result.Animations.Count}.");
            if (clips.Length == 0) continue;
            var clip = clips.Single();
            var motion = result.Animations.Single();
            var bindings = AnimationUtility.GetCurveBindings(clip).Where(b => typeof(Renderer).IsAssignableFrom(b.type)).ToArray();
            if (bindings.Length != motion.Properties.Count)
                throw new InvalidDataException($"{name} material channels {bindings.Length} vs {motion.Properties.Count}.");
            foreach (var group in bindings.GroupBy(b => b.propertyName))
            {
                var key = group.Key;
                var start = key.StartsWith("material._EmissionColor.") ? AnimatedProperty.EmissionRed : AnimatedProperty.MaterialRed;
                int axis = "rgba".IndexOf(key.Last());
                var tracks = motion.Properties.Where(t => t.Property == start + axis).ToArray();
                if (axis < 0 || tracks.Length != group.Count() || group.Any(b => b.type != typeof(MeshRenderer)))
                    throw new InvalidDataException($"{name} material binding {key} differs.");
                // GetEditorCurve resolves only the first duplicate binding.
                if (tracks.Length != 1) continue;
                var curve = AnimationUtility.GetEditorCurve(clip, group.Single());
                foreach (float time in new[] { 0f, .01f, .25f, .5f, .85f, 1f })
                    Check(curve.Evaluate(time), motion.Sample(tracks[0], time), TransformTolerance, $"{name} {key}");
            }
            var clone = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            try
            {
                var a = clone.GetComponentInChildren<Renderer>();
                var b = result.Roots.Single().GetComponentInChildren<Renderer>();
                var left = new MaterialPropertyBlock();
                var right = new MaterialPropertyBlock();
                foreach (float time in new[] { 0f, .01f, .25f, .5f, .85f, 1f, 0f })
                {
                    clip.SampleAnimation(clone, time);
                    result.SampleAnimation(motion, time);
                    a.GetPropertyBlock(left);
                    b.GetPropertyBlock(right);
                    foreach (var key in new[] { "_Color", "_EmissionColor" })
                        if (Vector4.Distance(left.GetColor(key), right.GetColor(key)) > TransformTolerance)
                            throw new InvalidDataException($"{name} {key} at {time} {left.GetColor(key)} vs {right.GetColor(key)}.");
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(clone); }
        }
        Debug.Log("MATERIAL_MOTION_OK");
    }

    private static void VerifyCustomProperties()
    {
        for (int index = 0; index < 13; index++)
        {
            string name = $"CustomMotion{index}";
            var clips = Clips($"Assets/{name}.fbx");
            using var stream = File.OpenRead(name + ".ulac");
            var scene = ScenePackage.Read(stream);
            if (clips.Length != (index is 1 or 4 or 8 ? 0 : 1) || clips.Length != scene.Animations.Count)
                throw new InvalidDataException($"{name} clip count {clips.Length} vs {scene.Animations.Count}.");
            if (clips.Length == 0) continue;
            var clip = clips.Single();
            var animation = scene.Animations.Single();
            Check(clip.length, animation.Duration, TransformTolerance, name + " duration");
            var bindings = AnimationUtility.GetCurveBindings(clip);
            if (!bindings.Select(b => b.propertyName).OrderBy(n => n)
                .SequenceEqual(animation.AnimatorCurves.Select(c => c.Name).OrderBy(n => n)))
                throw new InvalidDataException($"{name} parameter names differ.");
            if (index == 2 && !animation.AnimatorCurves.Select(c => c.Evaluate(1)).OrderBy(v => v)
                .SequenceEqual(new[] { 5f, 6f }))
                throw new InvalidDataException("Duplicate FBX parameter values were lost.");
            foreach (var binding in bindings)
            {
                if (binding.type != typeof(Animator) || binding.path.Length != 0)
                    throw new InvalidDataException($"{name} expected root Animator binding.");
                var expected = AnimationUtility.GetEditorCurve(clip, binding);
                var curve = animation.AnimatorCurves.First(c => c.Name == binding.propertyName);
                var actual = UnityScene.CreateAnimatorCurve(curve);
                if (expected.length != actual.length || expected.preWrapMode != actual.preWrapMode ||
                    expected.postWrapMode != actual.postWrapMode)
                    throw new InvalidDataException($"{name}/{curve.Name} key count {expected.length} vs {actual.length}.");
                foreach (float t in new[] { 0f, .125f, .3f, .49f, .5f, .51f, .875f, 1f })
                {
                    Check(expected.Evaluate(t), curve.Evaluate(t), TransformTolerance, name + " parameter");
                    Check(expected.Evaluate(t), actual.Evaluate(t), TransformTolerance, name + " restored parameter");
                }
            }
        }
        Debug.Log("CUSTOM_PROPERTIES_OK");
    }

    private static void VerifyConstraintMotion()
    {
        static Vector3 Offset(IConstraint c, int i) => c switch
        {
            PositionConstraint p => p.translationOffset,
            RotationConstraint r => r.rotationOffset,
            ScaleConstraint s => s.scaleOffset,
            ParentConstraint parent => i == 3 ? parent.GetTranslationOffset(0) : parent.GetRotationOffset(1),
            AimConstraint aim => i switch { 5 => aim.rotationOffset, 6 => aim.aimVector,
                7 => aim.upVector, _ => aim.worldUpVector },
            _ => throw new InvalidDataException("Unexpected constraint type.")
        };
        for (int i = 0; i < 9; i++)
        {
            string name = "MotionFollow" + i;
            string path = $"Assets/{name}.fbx";
            var clip = Clips(path).Single();
            using var stream = File.OpenRead(name + ".ulac");
            using var result = UnityScene.Export(ScenePackage.Read(stream));
            var motion = result.Animations.Single();
            if (motion.Properties.Count != AnimationUtility.GetCurveBindings(clip).Length)
                throw new InvalidDataException($"{name} property count differs.");
            var clone = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            try
            {
                var a = clone.GetComponentInChildren<IConstraint>();
                var b = result.Roots.Single().GetComponentInChildren<IConstraint>();
                foreach (float t in new[] { 0f, .2f, .25f, .5f, .75f, .8f, 1f, 0f })
                {
                    clip.SampleAnimation(clone, t);
                    result.SampleAnimation(motion, t);
                    Check(a.weight, b.weight, TransformTolerance, $"{name} weight at {t}");
                    for (int j = 0; j < 2; j++)
                        Check(a.GetSource(j).weight, b.GetSource(j).weight, TransformTolerance, $"{name} source {j} at {t}");
                    if (Vector3.Distance(Offset(a, i), Offset(b, i)) > (i == 4 ? .002f : TransformTolerance))
                        throw new InvalidDataException($"{name} offset at {t}: {Offset(a,i)} vs {Offset(b,i)}.");
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(clone); }
        }
        Debug.Log("CONSTRAINT_MOTION_OK");
    }

    private static void VerifyProperties(string asset)
    {
        string path = $"Assets/{asset}.fbx";
        var clip = Clips(path).Single();
        using var stream = File.OpenRead(asset + ".ulac");
        using var result = UnityScene.Export(ScenePackage.Read(stream));
        var motion = result.Animations.Single();
        var bindings = AnimationUtility.GetCurveBindings(clip);
        if (bindings.Length != motion.Properties.Count)
            throw new InvalidDataException($"{asset} property binding count mismatch.");
        foreach (var track in motion.Properties)
        {
            string field = track.Property switch
            {
                AnimatedProperty.CameraNearClipCurve => "m_NearClip",
                AnimatedProperty.CameraFarClipCurve => "m_FarClip",
                _ => null
            };
            if (field == null) continue;
            var curve = AnimationUtility.GetEditorCurve(clip, bindings.Single(b => b.propertyName == field));
            Check(track.Samples[0], curve.Evaluate(0), TransformTolerance, field);
            Check(track.Samples[track.Samples.Count - 1], curve.Evaluate(clip.length), TransformTolerance, field);
        }
        if (motion.Properties.Count != 4) throw new InvalidDataException($"{asset} expected four property tracks.");
        var clone = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path));
        try
        {
            var root = result.Roots.Single();
            foreach (float t in new[] { 0f, .2f, .5f, .8f, 1f, 0f })
            {
                clip.SampleAnimation(clone, t);
                result.SampleAnimation(motion, t);
                void Match(float x, float y, string field) =>
                    Check(y, x, TransformTolerance, $"{asset} {field} at {t}");
                if (asset == "MotionColors")
                {
                    foreach (string lamp in new[] { "Lamp1", "Lamp2" })
                    {
                        var a = clone.transform.Find(lamp).GetComponent<Light>();
                        var b = root.transform.Find(lamp).GetComponent<Light>();
                        Match(a.intensity, b.intensity, "intensity");
                        Match(Vector4.Distance(a.color, b.color), 0, "color");
                    }
                }
                else if (asset is "MotionLamp" or "AttrMotionLamp" or "AttrReverseLamp")
                {
                    var a = clone.transform.Find("Lamp2").GetComponent<Light>();
                    var b = root.transform.Find("Lamp2").GetComponent<Light>();
                    Match(a.intensity, b.intensity, "intensity");
                    Match(Vector4.Distance(a.color, b.color), 0, "color");
                    Match(a.range, b.range, "range");
                    Match(a.spotAngle, b.spotAngle, "angle");
                }
                else
                {
                    var a = clone.transform.Find("Cam0").GetComponent<Camera>();
                    var b = root.transform.Find("Cam0").GetComponent<Camera>();
                    if (asset is "Aimed6" or "Aimed7")
                        Match(a.GetComponent<UnityEngine.Animations.LookAtConstraint>().roll,
                            b.GetComponent<UnityEngine.Animations.LookAtConstraint>().roll, "roll");
                    Match(a.nearClipPlane, b.nearClipPlane, "near");
                    Match(a.farClipPlane, b.farClipPlane, "far");
                    Match(a.focalLength, b.focalLength, "focal length");
                    Match(a.focusDistance, b.focusDistance, "focus distance");
                    Match(Vector2.Distance(a.sensorSize, b.sensorSize), 0, "sensor");
                    Match(Vector2.Distance(a.lensShift, b.lensShift), 0, "shift");
                    for (int i = 0; i < 16; i++)
                        Match(a.projectionMatrix[i], b.projectionMatrix[i], $"projection[{i}]");
                    if (asset == "MotionSensor")
                    {
                        // SampleAnimation leaves the FOV getter stale on a sensor-only clip.
                        Match(a.fieldOfView, Camera.FocalLengthToFieldOfView(60, 20.32f), "Editor cached FOV");
                        Match(Camera.FocalLengthToFieldOfView(a.focalLength, a.sensorSize.y), b.fieldOfView, "physical FOV");
                        if (Mathf.Abs(a.fieldOfView - b.fieldOfView) > TransformTolerance)
                            Debug.Log($"FBX_FOV_CACHE t={t} editor={a.fieldOfView} runtime={b.fieldOfView}");
                    }
                    else Match(a.fieldOfView, b.fieldOfView, "FOV");
                }
            }
        }
        finally { UnityEngine.Object.DestroyImmediate(clone); }
        NumericChecks.Report(asset);
    }

    private static void VerifyVisibility(string asset, bool animated)
    {
        string path = $"Assets/{asset}.fbx";
        var clips = Clips(path);
        using var stream = File.OpenRead(asset + ".ulac");
        using var result = UnityScene.Export(ScenePackage.Read(stream));
        if (!animated)
        {
            if (clips.Length != 0 || result.Animations.Count != 0)
                throw new InvalidDataException($"{asset} should have no animation.");
            return;
        }
        var clip = clips.Single();
        var motion = result.Animations.Single();
        var visibility = motion.Visibility.Single();
        var binding = AnimationUtility.GetCurveBindings(clip).Single(b => b.propertyName == "m_Enabled");
        if (binding.type != typeof(Renderer) || binding.path != "Body")
            throw new InvalidDataException($"{asset} unexpected visibility binding.");
        var curve = AnimationUtility.GetEditorCurve(clip, binding);
        Check(motion.Duration, clip.length, TransformTolerance, asset);
        for (int i = 0; i < visibility.Samples.Count; ++i)
            Check(visibility.Samples[i], curve.Evaluate(i / clip.frameRate), TransformTolerance, $"{asset} frame {i}");
        var clone = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path));
        try
        {
            var expected = clone.GetComponentInChildren<Renderer>(true);
            var actual = result.Roots.Single().GetComponentInChildren<Renderer>(true);
            foreach (float time in new[] { 0f, .2f, .49f, .5f, .51f, .95f, .99f, 1f, 0f })
            {
                clip.SampleAnimation(clone, time);
                result.SampleAnimation(motion, time);
                if (expected.enabled != actual.enabled)
                    throw new InvalidDataException($"{asset} visibility mismatch at {time} s.");
            }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(clone);
        }
    }

    private static AnimationClip[] Clips(string path) => AssetDatabase.LoadAllAssetsAtPath(path)
        .OfType<AnimationClip>().Where(c => !c.name.StartsWith("__preview__", StringComparison.Ordinal)).ToArray();

    private static void VerifyTrackSelection(string asset, int count)
    {
        using var input = File.OpenRead(asset + ".ulac");
        var scene = ScenePackage.Read(input);
        var clips = Clips($"Assets/{asset}.fbx");
        if (scene.Animations.Count != count || clips.Length != count)
            throw new InvalidDataException($"{asset} expected {count} clips, got {clips.Length} and {scene.Animations.Count}.");
        if (count == 0) return;
        var animation = scene.Animations.Single();
        var track = animation.Transforms.Single();
        if (track.Samples.Any(s => !s.Equals(track.Samples[0])))
            throw new InvalidDataException("Constant keys produced motion.");
    }

    private static void VerifyLayer(GameObject source, AnimationClip baseClip, AnimationClip clip,
        SceneAnimation basis, SceneAnimation layer, string label)
    {
        var graph = PlayableGraph.Create();
        try
        {
            var animator = source.GetComponent<Animator>();
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            var mixer = AnimationLayerMixerPlayable.Create(graph, 2);
            var a = AnimationClipPlayable.Create(graph, baseClip);
            var b = AnimationClipPlayable.Create(graph, clip);
            graph.Connect(a, 0, mixer, 0);
            graph.Connect(b, 0, mixer, 1);
            mixer.SetLayerAdditive(1, true);
            mixer.SetInputWeight(0, 1);
            AnimationPlayableOutput.Create(graph, "Additive", animator).SetSourcePlayable(mixer);
            graph.Play();
            var light = source.transform.Find("Lamp2")?.GetComponent<Light>();
            var (arm, skin, shape) = light ? default : FindTargets(source);
            foreach (float weight in new[] { 0f, .5f, 1f })
            {
                a.SetTime(.1);
                b.SetTime(.4);
                mixer.SetInputWeight(1, weight);
                graph.Evaluate(0);
                var field = label + " weight " + weight;
                if (light)
                {
                    foreach (var channel in layer.Properties)
                    {
                        var initialTrack = basis.Properties.Single(t => t.NodeId == channel.NodeId && t.Property == channel.Property);
                        float expected = channel.Property switch
                        {
                            AnimatedProperty.LightIntensity => light.intensity,
                            AnimatedProperty.LightRange => light.range,
                            AnimatedProperty.LightRed => light.color.r,
                            AnimatedProperty.LightSpotAngle => light.spotAngle,
                            _ => throw new InvalidDataException("Unexpected additive light property.")
                        };
                        Check(layer.SampleAdditive(channel, .4, basis.Sample(initialTrack, .1), weight),
                            expected, TransformTolerance, field + " " + channel.Property);
                    }
                    continue;
                }
                var start = basis.Sample(basis.Transforms.Single(), .1);
                float initial = basis.Sample(basis.BlendShapes.Single(), .1);
                var actual = layer.SampleAdditive(layer.Transforms.Single(), .4, start, weight);
                var p = actual.Position;
                var q = actual.Rotation;
                var s = actual.Scale;
                Check(Vector3.Distance(arm.localPosition, new Vector3(p.X, p.Y, p.Z)), 0, TransformTolerance, field + " position");
                Check(Quaternion.Angle(arm.localRotation, new Quaternion(q.X, q.Y, q.Z, q.W)), 0, RotationTolerance, field + " rotation");
                Check(Vector3.Distance(arm.localScale, new Vector3(s.X, s.Y, s.Z)), 0, TransformTolerance, field + " scale");
                Check(layer.SampleAdditive(layer.BlendShapes.Single(), .4, initial, weight),
                    skin.GetBlendShapeWeight(shape), WeightTolerance, field + " shape");
            }
        }
        finally { graph.Destroy(); }
    }

    private static void VerifyAdditiveRoundTrip(GameObject source, AnimationClip[] clips, SceneDocument basis, string model, bool attach)
    {
        var scene = new SceneDocument();
        if (attach)
        {
            using var input = File.OpenRead(model + ".ulac");
            scene = ScenePackage.Read(input);
            clips = scene.Animations.Select(a => clips.Single(c => c.name == a.Name)).ToArray();
            for (int i = 0; i < clips.Length; i++)
                Unilacrum.Editor.AnimationCurveImporter.Attach(scene, i, clips[i]);
        }
        else
        {
            scene.AddNode("root", "Root");
            foreach (var animation in Unilacrum.Editor.AnimationCurveImporter.ImportAll(clips))
                scene.AddAnimation(animation);
        }
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        var saved = ScenePackage.Read(bytes);
        var restored = Unilacrum.Editor.AnimationClipExporter.CreateAll(saved.Animations, out var previews);
        try
        {
            if (previews.Length != 1 || restored.Length != clips.Length)
                throw new InvalidDataException("Expected one shared take preview for " + model);
            var off = restored.Single(c => c.name == "Off");
            var initial = basis.Animations.Single(c => c.Name == "Off");
            for (int i = 0; i < clips.Length; i++)
            {
                string label = model + "/" + clips[i].name + " restored";
                var expected = AnimationUtility.GetAnimationClipSettings(clips[i]);
                var actual = AnimationUtility.GetAnimationClipSettings(restored[i]);
                var layer = basis.Animations.Single(c => c.Name == clips[i].name);
                Check(saved.Animations[i].StartTime, layer.StartTime, TransformTolerance, label + " start");
                if (expected.hasAdditiveReferencePose != actual.hasAdditiveReferencePose)
                    throw new InvalidDataException(label + " reference flag");
                if (expected.hasAdditiveReferencePose)
                {
                    var reference = expected.additiveReferencePoseClip == clips[i] ? restored[i] : previews[0];
                    if (actual.additiveReferencePoseClip != reference)
                        throw new InvalidDataException(label + " reference source");
                    Check(actual.additiveReferencePoseTime, expected.additiveReferencePoseTime, TransformTolerance, label + " time");
                }
                VerifyLayer(source, off, restored[i], initial, layer, label);
            }
        }
        finally
        {
            foreach (var clip in restored.Concat(previews)) UnityEngine.Object.DestroyImmediate(clip);
        }
    }

    private static void VerifyHumanShape()
    {
        const string path = "Assets/HumanShape.fbx";
        var clip = Clips(path).Single();
        var compact = Unilacrum.Editor.HumanMotionImporter.Import(clip, false);
        if (compact.HasImportedCurves || compact.AdditiveReference.Source.HasImportedCurves)
            throw new InvalidDataException("Pose-only import retained bindings.");
        var scene = new SceneDocument();
        scene.AddNode("root", "Root");
        scene.AddAnimation(Unilacrum.Editor.HumanMotionImporter.Import(clip));
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        var saved = ScenePackage.Read(bytes).Animations.Single();
        var restored = Unilacrum.Editor.AnimationClipExporter.CreateAll(new[] { saved }, out var previews);
        try
        {
            var original = AnimationUtility.GetAnimationClipSettings(clip).additiveReferencePoseClip;
            Compare(clip, restored.Single());
            Compare(original, previews.Single());
            VerifyHumanPlayback(clip, restored.Single(), AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponent<Animator>());
        }
        finally
        {
            foreach (var c in restored.Concat(previews)) UnityEngine.Object.DestroyImmediate(c);
        }
        Debug.Log("HUMAN_SHAPE_OK");

        static void Compare(AnimationClip source, AnimationClip copy)
        {
            var bindings = AnimationUtility.GetCurveBindings(source);
            var rebuilt = AnimationUtility.GetCurveBindings(copy);
            if (!bindings.Any(b => b.type == typeof(Transform)) ||
                !bindings.Any(b => b.propertyName == "blendShape.Raise") || bindings.Length != rebuilt.Length)
                throw new InvalidDataException("Missing mixed Humanoid channels.");
            foreach (var b in bindings.Where(b => b.type != typeof(Animator)))
            {
                var a = AnimationUtility.GetEditorCurve(source, b);
                var c = AnimationUtility.GetEditorCurve(copy, b);
                if (c == null) throw new InvalidDataException("Missing " + b.propertyName);
                foreach (float fraction in new[] { 0f, .17f, .63f, 1f })
                {
                    float t = fraction * source.length;
                    Check(a.Evaluate(t), c.Evaluate(t), TransformTolerance, b.propertyName);
                }
            }
        }
    }

    private static void VerifyHumanAdditive(bool attach)
    {
        var clips = Clips("Assets/HumanAdd.fbx");
        var scene = new SceneDocument();
        scene.AddNode("root", "Root");
        if (clips.Length != 3) throw new InvalidDataException("Expected three Humanoid additive slices.");
        foreach (var slice in Unilacrum.Editor.HumanMotionImporter.ImportAll(clips))
            scene.AddAnimation(slice);
        var compact = Unilacrum.Editor.HumanMotionImporter.ImportAll(clips, false);
        var preview = compact.Where(c => c.AdditiveReference.UsesPreview)
            .Select(c => c.AdditiveReference.Source).Distinct().Single();
        if (preview.HumanMotion.SourceCurves.Count != 0 || preview.HasImportedCurves)
            throw new InvalidDataException("Compact preview retained curves.");
        for (int i = 0; i < clips.Length; i++)
        {
            bool rejected = false;
            try { Unilacrum.Editor.AnimationCurveImporter.Attach(scene, i, clips[(i + 1) % clips.Length]); }
            catch (InvalidDataException) { rejected = true; }
            if (!rejected || scene.Animations[i].ImportedCurves.Count != 0)
                throw new InvalidDataException("Mismatched additive attachment accepted.");
            if (attach) Unilacrum.Editor.AnimationCurveImporter.Attach(scene, i, clips[i]);
        }
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        var saved = ScenePackage.Read(bytes);
        var restored = Unilacrum.Editor.AnimationClipExporter.CreateAll(saved.Animations, out var previews);
        try
        {
            if (previews.Length != 1) throw new InvalidDataException("Missing Humanoid preview.");
            for (int i = 0; i < clips.Length; i++)
            {
                var reference = saved.Animations[i].AdditiveReference;
                var expected = AnimationUtility.GetAnimationClipSettings(clips[i]);
                var actual = AnimationUtility.GetAnimationClipSettings(restored[i]);
                bool external = clips[i].name != "Inside";
                if (reference == null || reference.UsesPreview != external || !actual.hasAdditiveReferencePose ||
                    actual.additiveReferencePoseClip != (external ? previews[0] : restored[i]))
                    throw new InvalidDataException("Changed Humanoid reference.");
                Check(reference.Frame, clips[i].name == "After" ? 28 : external ? 2 : 10.5, TransformTolerance, "Humanoid reference frame");
                Check(actual.additiveReferencePoseTime, expected.additiveReferencePoseTime, TransformTolerance, "Humanoid reference time");
                var a = Unilacrum.Editor.HumanMotionImporter.Import(expected.additiveReferencePoseClip)
                    .SampleHumanPose(expected.additiveReferencePoseTime);
                var b = reference.Source.SampleHumanPose(reference.SampleTime);
                var rebuilt = Unilacrum.Editor.HumanMotionImporter.Import(actual.additiveReferencePoseClip)
                    .SampleHumanPose(actual.additiveReferencePoseTime);
                for (int j = 0; j < a.Muscles.Count; j++)
                    Check(a.Muscles[j], rebuilt.Muscles[j], TransformTolerance, "rebuilt reference muscle");
                for (int j = 0; j < a.Muscles.Count; j++)
                    Check(a.Muscles[j], b.Muscles[j], TransformTolerance, "Humanoid reference muscle");
            }
        }
        finally
        {
            foreach (var clip in restored.Concat(previews)) UnityEngine.Object.DestroyImmediate(clip);
        }
        Debug.Log("HUMAN_ADDITIVE_OK");
    }

    private static void VerifyAdditive()
    {
        foreach (string model in new[] { "AddPose", "AddShift", "AddMixed", "AddLamp" })
        {
            string path = $"Assets/{model}.fbx";
            var clips = Clips(path);
            var configs = ((ModelImporter)AssetImporter.GetAtPath(path)).clipAnimations;
            using var input = File.OpenRead(model + ".ulac");
            var scene = ScenePackage.Read(input);
            using var result = UnityScene.Export(scene);
            if (clips.Length != 9 || result.Animations.Count != clips.Length)
                throw new InvalidDataException("Missing additive clips.");
            var source = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            try
            {
                VerifyAdditiveRoundTrip(source, clips, scene, model, false);
                VerifyAdditiveRoundTrip(source, clips, scene, model, true);
                bool light = model == "AddLamp";
                var (expected, renderer, index) = light ? default : FindTargets(source);
                var (arm, skin, shape) = light ? default : FindTargets(result.Roots.Single());
                SceneAnimation preview = null;
                foreach (var animation in result.Animations)
                {
                    string label = model + "/" + animation.Name;
                    var clip = clips.Single(c => c.name == animation.Name);
                    var config = configs.Single(c => c.name == clip.name);
                    var settings = AnimationUtility.GetAnimationClipSettings(clip);
                    VerifyLayer(source, clips.Single(c => c.name == "Off"), clip,
                        result.Animations.Single(c => c.Name == "Off"), animation, label);
                    var reference = animation.AdditiveReference;
                    if (settings.hasAdditiveReferencePose != (reference != null))
                        throw new InvalidDataException(label + " reference flag");
                    if (reference == null) continue;
                    bool external = settings.additiveReferencePoseClip != clip;
                    if (reference.UsesPreview != external || (reference.Source == animation) == external)
                        throw new InvalidDataException(label + " reference source");
                    if (external)
                    {
                        if (preview != null && preview != reference.Source)
                            throw new InvalidDataException(label + " duplicated preview");
                        preview = reference.Source;
                    }
                    Check(reference.Frame, config.additiveReferencePoseFrame, TransformTolerance, label + " frame");
                    Check(reference.Time, settings.additiveReferencePoseTime, TransformTolerance, label + " time");
                    settings.additiveReferencePoseClip.SampleAnimation(source, settings.additiveReferencePoseTime);
                    result.SampleAdditiveReference(animation);
                    if (light)
                    {
                        if (animation.Properties.Count != 4) throw new InvalidDataException(label + " light channels");
                        var a = source.transform.Find("Lamp2").GetComponent<Light>();
                        var b = result.Roots.Single().transform.Find("Lamp2").GetComponent<Light>();
                        Check(a.intensity, b.intensity, TransformTolerance, label + " intensity");
                        Check(a.range, b.range, TransformTolerance, label + " range");
                        Check(a.spotAngle, b.spotAngle, TransformTolerance, label + " angle");
                        Check(Vector4.Distance(a.color, b.color), 0, TransformTolerance, label + " color");
                        continue;
                    }
                    Check(Vector3.Distance(expected.localPosition, arm.localPosition), 0, TransformTolerance, label + " position");
                    Check(Quaternion.Angle(expected.localRotation, arm.localRotation), 0, RotationTolerance, label + " rotation");
                    Check(Vector3.Distance(expected.localScale, arm.localScale), 0, TransformTolerance, label + " scale");
                    Check(skin.GetBlendShapeWeight(shape), renderer.GetBlendShapeWeight(index), WeightTolerance, label + " shape");
                }
                if (preview == null) throw new InvalidDataException("Expected a source take preview.");
            }
            finally { UnityEngine.Object.DestroyImmediate(source); }
        }
        NumericChecks.Report("additive");
        Debug.Log("ADDITIVE_OK");
    }

    private static void VerifyPlayback()
    {
        foreach (string model in new[] { "LoopArm", "LoopTurn", "LoopTilt", "LoopHeight", "LoopFree", "LoopLamp", "LoopPath", "LoopVisible" })
        {
            string path = $"Assets/{model}.fbx";
            var clips = Clips(path);
            var settings = ((ModelImporter)AssetImporter.GetAtPath(path)).clipAnimations;
            using var input = File.OpenRead(model + ".ulac");
            var scene = ScenePackage.Read(input);
            using var result = UnityScene.Export(scene);
            if (clips.Length != 6 || result.Animations.Count != clips.Length)
                throw new InvalidDataException("Missing loop clips.");
            var actual = result.Roots.Single();
            bool light = model == "LoopLamp";
            bool visibility = model == "LoopVisible";
            var (arm, skin, shape) = light || visibility ? default : FindTargets(actual);
            foreach (var animation in result.Animations)
            {
                var clip = clips.Single(c => c.name == animation.Name);
                var config = settings.Single(c => c.name == clip.name);
                string label = model + "/" + clip.name;
                if (animation.LoopTime != clip.isLooping || animation.LoopPose != config.loopPose)
                    throw new InvalidDataException(label + " loop flags");
                Check(animation.CycleOffset, config.cycleOffset, TransformTolerance, label + " offset");
                var source = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path));
                var graph = PlayableGraph.Create();
                try
                {
                    var (expected, renderer, index) = light || visibility ? default : FindTargets(source);
                    var animator = source.GetComponent<Animator>();
                    animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    var playable = AnimationClipPlayable.Create(graph, clip);
                    AnimationPlayableOutput.Create(graph, "Test", animator).SetSourcePlayable(playable);
                    graph.Play();
                    foreach (double phase in new[] { 0, .25, .5, .75, 1, 1.25, -.25, 2.5, 0 })
                    {
                        playable.SetTime(phase * clip.length);
                        graph.Evaluate(0);
                        result.SamplePlayback(animation, phase * animation.Duration);
                        string field = label + " phase " + phase;
                        Check(Vector3.Distance(source.transform.localPosition, actual.transform.localPosition), 0, TransformTolerance, field + " root position");
                        Check(Quaternion.Angle(source.transform.localRotation, actual.transform.localRotation), 0, RotationTolerance, field + " root rotation");
                        if (visibility)
                        {
                            if (actual.GetComponentInChildren<Renderer>(true).enabled != source.GetComponentInChildren<Renderer>(true).enabled)
                                throw new InvalidDataException(field + " visibility");
                            continue;
                        }
                        if (light)
                        {
                            var a = actual.transform.Find("Lamp2").GetComponent<Light>();
                            var b = source.transform.Find("Lamp2").GetComponent<Light>();
                            Check(a.intensity, b.intensity, TransformTolerance, field + " intensity");
                            Check(a.range, b.range, TransformTolerance, field + " range");
                            Check(a.spotAngle, b.spotAngle, TransformTolerance, field + " angle");
                            Check(Vector4.Distance(a.color, b.color), 0, TransformTolerance, field + " color");
                            continue;
                        }
                        Check(Vector3.Distance(expected.localPosition, arm.localPosition), 0, TransformTolerance, field + " arm position");
                        Check(Quaternion.Angle(expected.localRotation, arm.localRotation), 0, RotationTolerance, field + " arm rotation");
                        Check(Vector3.Distance(expected.localScale, arm.localScale), 0, TransformTolerance, field + " scale");
                        Check(skin.GetBlendShapeWeight(shape), renderer.GetBlendShapeWeight(index), WeightTolerance, field + " shape");
                    }
                    if (light || visibility) continue;
                    clip.SampleAnimation(source, clip.length * 1.25f);
                    result.SampleAnimation(animation, animation.Duration * 1.25);
                    Check(Vector3.Distance(expected.localPosition, arm.localPosition), 0, TransformTolerance, label + " raw position");
                    Check(skin.GetBlendShapeWeight(shape), renderer.GetBlendShapeWeight(index), WeightTolerance, label + " raw shape");
                }
                finally
                {
                    graph.Destroy();
                    UnityEngine.Object.DestroyImmediate(source);
                }
            }
        }
        NumericChecks.Report("loop");
        Debug.Log("LOOP_OK");
    }

    private static void VerifyMotion()
    {
        foreach (string model in new[] { "Travel", "Heading", "Lift", "ChildTravel", "PathTravel", "SoloTravel", "StillTravel", "StartTravel", "DefaultTravel", "MixedTravel" })
        {
            string path = $"Assets/{model}.fbx";
            var clips = Clips(path);
            using var input = File.OpenRead(model + ".ulac");
            var scene = ScenePackage.Read(input);
            using var result = UnityScene.Export(scene);
            var settings = ((ModelImporter)AssetImporter.GetAtPath(path)).clipAnimations;
            int expectedCount = model == "Heading" || model == "Lift" || model == "Travel" || model == "MixedTravel" ? 6 : 2;
            if (clips.Length != expectedCount || result.Animations.Count != clips.Length)
                throw new InvalidDataException("Missing motion clips.");
            foreach (var animation in result.Animations)
            {
                var clip = clips.Single(c => c.name == animation.Name);
                string label = model + "/" + clip.name;
                var config = settings.Single(c => c.name == clip.name);
                var options = animation.RootSettings;
                if (config.lockRootRotation != options.LockRootRotation ||
                    config.lockRootHeightY != options.LockRootHeightY ||
                    config.lockRootPositionXZ != options.LockRootPositionXZ ||
                    config.keepOriginalOrientation != options.KeepOriginalOrientation ||
                    config.keepOriginalPositionY != options.KeepOriginalPositionY ||
                    config.keepOriginalPositionXZ != options.KeepOriginalPositionXZ)
                    throw new InvalidDataException(label + " root settings");
                Check(options.HeightOffset, config.heightOffset, TransformTolerance, label + " height offset");
                Check(options.RotationOffset, config.rotationOffset, TransformTolerance, label + " rotation offset");
                var motion = animation.Motion;
                if (motion == null || (motion.Root != null) != clip.hasRootCurves)
                    throw new InvalidDataException(label + " motion type");
                var bindings = AnimationUtility.GetCurveBindings(clip).Where(b => b.type == typeof(Animator)).ToArray();
                var tracks = new[] { (Prefix: "Root", Track: motion.Root), (Prefix: "Motion", Track: motion.Node) }
                    .Where(t => t.Track != null).ToArray();
                if (bindings.Length != 7 * tracks.Length) throw new InvalidDataException(label + " motion binding count");
                foreach (var (prefix, track) in tracks)
                {
                    AnimationCurve Curve(string suffix) => AnimationUtility.GetEditorCurve(clip,
                        bindings.Single(b => b.path == "" && b.propertyName == prefix + suffix));
                    var curves = new[] { Curve("T.x"), Curve("T.y"), Curve("T.z"), Curve("Q.x"), Curve("Q.y"), Curve("Q.z"), Curve("Q.w") };
                    for (int i = 0; i < animation.SampleCount; i++)
                    {
                        float time = i / clip.frameRate;
                        var pose = track.Samples[i];
                        var p = pose.Position;
                        var q = pose.Rotation;
                        float V(int axis) => curves[axis].Evaluate(time);
                        Check(Vector3.Distance(new Vector3(p.X, p.Y, p.Z), new Vector3(V(0), V(1), V(2))),
                            0, TransformTolerance, label + " motion translation");
                        Check(Quaternion.Angle(new Quaternion(q.X, q.Y, q.Z, q.W), new Quaternion(V(3), V(4), V(5), V(6)).normalized),
                            0, RotationTolerance, label + " motion orientation");
                    }
                }
                var source = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path));
                try
                {
                    var root = result.Roots.Single().transform;
                    if (result.IdMap[motion.RootId] != root.gameObject) throw new InvalidDataException(label + " motion root");
                    Check(animation.Duration, clip.length, TransformTolerance, label + " duration");
                    for (int i = 0; i < animation.SampleCount; i++)
                    {
                        float time = i / clip.frameRate;
                        clip.SampleAnimation(source, time);
                        result.SampleAnimation(animation, time);
                        void Compare(Transform expected, Transform actual)
                        {
                            string field = label + " " + expected.name + " at " + time;
                            Check(Vector3.Distance(expected.localPosition, actual.localPosition), 0, TransformTolerance, field + " position");
                            Check(Quaternion.Angle(expected.localRotation, actual.localRotation), 0, RotationTolerance, field + " rotation");
                            Check(Vector3.Distance(expected.localScale, actual.localScale), 0, TransformTolerance, field + " scale");
                        }
                        Compare(source.transform, root);
                        foreach (string child in new[] { "Arm", "Arm/Tip", "Body" })
                            Compare(source.transform.Find(child), root.Find(child));
                    }
                }
                finally { UnityEngine.Object.DestroyImmediate(source); }
            }
        }
        NumericChecks.Report("motion");
        Debug.Log("MOTION_OK");
    }

    private static void VerifyCurves()
    {
        var clips = Clips("Assets/Parametric.fbx");
        using var input = File.OpenRead("Parametric.ulac");
        var scene = ScenePackage.Read(input);
        if (clips.Length != 4 || scene.Animations.Count != clips.Length)
            throw new InvalidDataException("Missing parameter clips.");
        foreach (var animation in scene.Animations)
        {
            var clip = clips.Single(c => c.name == animation.Name);
            Check(animation.Duration, clip.length, TransformTolerance, clip.name + " parameter duration");
            var bindings = AnimationUtility.GetCurveBindings(clip).Where(b => b.type == typeof(Animator)).ToArray();
            if (bindings.Length != 3 || animation.AnimatorCurves.Count != bindings.Length)
                throw new InvalidDataException($"Parameter count in {clip.name}.");
            foreach (var binding in bindings)
            {
                if (binding.path != "") throw new InvalidDataException("Expected a root Animator binding.");
                var expected = AnimationUtility.GetEditorCurve(clip, binding);
                var curve = animation.AnimatorCurves.Single(c => c.Name == binding.propertyName);
                var actual = UnityScene.CreateAnimatorCurve(curve);
                if (actual.preWrapMode != expected.preWrapMode || actual.postWrapMode != expected.postWrapMode ||
                    actual.length != expected.length || actual.length != 3)
                    throw new InvalidDataException($"Parameter shape in {clip.name}/{curve.Name}.");
                for (int i = 0; i < actual.length; i++)
                {
                    var a = actual[i];
                    var e = expected[i];
                    if (a.weightedMode != e.weightedMode) throw new InvalidDataException("Curve weighting.");
                    Check(a.time, e.time, TransformTolerance, "key time");
                    Check(a.value, e.value, TransformTolerance, "key value");
                    Check(a.inWeight, e.inWeight, TransformTolerance, "in weight");
                    Check(a.outWeight, e.outWeight, TransformTolerance, "out weight");
                    Check(a.inTangent, e.inTangent, TransformTolerance, "in slope");
                    if (float.IsInfinity(e.outTangent))
                    {
                        if (a.outTangent != e.outTangent) throw new InvalidDataException("Step tangent.");
                    }
                    else Check(a.outTangent, e.outTangent, TransformTolerance, "out slope");
                }
                for (int i = -8; i <= 40; i++)
                {
                    float time = clip.length * i / 32;
                    Check(actual.Evaluate(time), expected.Evaluate(time), TransformTolerance, clip.name + "/" + curve.Name);
                }
            }
        }
        NumericChecks.Report("curves");
        Debug.Log("CURVES_OK");
    }

    private static void VerifyMasks()
    {
        foreach (string asset in new[] { "Masked", "MaskOnly", "CopiedMask" })
        {
            string path = $"Assets/{asset}.fbx";
            var clips = Clips(path);
            var settings = ((ModelImporter)AssetImporter.GetAtPath(path)).clipAnimations;
            using var input = File.OpenRead(asset + ".ulac");
            var scene = ScenePackage.Read(input);
            if (clips.Length != 5 || scene.Animations.Count != clips.Length)
                throw new InvalidDataException("Missing masked clips.");
            foreach (var animation in scene.Animations)
            {
                var clip = clips.Single(c => c.name == animation.Name);
                var config = settings.Single(c => c.name == clip.name);
                var imported = Unilacrum.Editor.AnimationCurveImporter.Import(clip).Mask;
                if (imported == null || imported.Mode != animation.Mask.Mode ||
                    !imported.Body.SequenceEqual(animation.Mask.Body) ||
                    imported.Source?.Guid != animation.Mask.Source?.Guid ||
                    imported.Source?.FileId != animation.Mask.Source?.FileId ||
                    !imported.Transforms.Select(t => (t.Path, t.Weight > 0))
                        .SequenceEqual(animation.Mask.Transforms.Select(t => (t.Path, t.Weight > 0))))
                    throw new InvalidDataException($"Editor mask mismatch in {asset}/{clip.name}.");
                if (asset == "CopiedMask" &&
                    (!config.maskSource || !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(config.maskSource, out string guid, out long id) ||
                     animation.Mask.Source?.Guid != guid || animation.Mask.Source.FileId != id || animation.Mask.Source.Type != 2))
                    throw new InvalidDataException($"Lost source mask reference in {clip.name}.");
                var bindings = AnimationUtility.GetCurveBindings(clip);
                if (animation.Events.Count != clip.events.Length ||
                    animation.Transforms.Count != bindings.Where(b => b.type == typeof(Transform)).Select(b => b.path).Distinct().Count() ||
                    animation.BlendShapes.Count != bindings.Count(b => b.propertyName.StartsWith("blendShape.")) ||
                    (int)animation.Mask.Mode != (int)config.maskType)
                    throw new InvalidDataException($"Mask binding mismatch in {asset}/{clip.name}.");
                Check(animation.Duration, clip.length, TransformTolerance, clip.name + " mask duration");
                using var result = UnityScene.Export(scene);
                var source = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path));
                var expected = new AvatarMask();
                var actual = UnityScene.CreateAvatarMask(animation.Mask);
                try
                {
                    config.ConfigureMaskFromClip(ref expected);
                    if (expected.transformCount != actual.transformCount) throw new InvalidDataException("Mask path count.");
                    for (int i = 0; i < expected.transformCount; i++)
                        if (expected.GetTransformPath(i) != actual.GetTransformPath(i) ||
                            expected.GetTransformActive(i) != actual.GetTransformActive(i))
                            throw new InvalidDataException($"Mask path mismatch in {clip.name}.");
                    for (int i = 0; i < (int)AvatarMaskBodyPart.LastBodyPart; i++)
                        if (expected.GetHumanoidBodyPartActive((AvatarMaskBodyPart)i) !=
                            actual.GetHumanoidBodyPartActive((AvatarMaskBodyPart)i))
                            throw new InvalidDataException("Body mask mismatch.");
                    var (arm, skin, shape) = FindTargets(source);
                    var (restored, renderer, index) = FindTargets(result.Roots.Single());
                    foreach (float time in new[] { .1f, .35f, .55f })
                    {
                        clip.SampleAnimation(source, time);
                        result.SampleAnimation(animation, time);
                        Check(Vector3.Distance(arm.localPosition, restored.localPosition), 0, TransformTolerance, clip.name + " position");
                        Check(Quaternion.Angle(arm.localRotation, restored.localRotation), 0, RotationTolerance, clip.name + " rotation");
                        Check(Vector3.Distance(arm.localScale, restored.localScale), 0, TransformTolerance, clip.name + " scale");
                        Check(skin.GetBlendShapeWeight(shape), renderer.GetBlendShapeWeight(index), WeightTolerance, clip.name + " weight");
                    }
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(source);
                    UnityEngine.Object.DestroyImmediate(expected);
                    UnityEngine.Object.DestroyImmediate(actual);
                }
            }
        }
        NumericChecks.Report("masks");
        Debug.Log("MASKS_OK");
    }

    public static void VerifyEditorEvents(AnimationClip clip, params SceneAnimation[] imported)
    {
        var scene = new SceneDocument();
        scene.AddNode("root", "Root");
        foreach (var animation in imported) scene.AddAnimation(animation);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        var avatar = AssetDatabase.LoadAssetAtPath<Avatar>("Assets/Human.fbx");
        if (!avatar || !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(avatar, out string guid, out long id))
            throw new InvalidDataException("Missing editor event object.");
        using var result = UnityScene.Export(ScenePackage.Read(bytes), null, null, null, link =>
            link.Guid == guid && link.FileId == id && link.Type == 3 ? avatar : null);
        var expected = clip.events;
        if (expected.Length == 0 || expected.Count(e => e.objectReferenceParameter == avatar) != 1 ||
            result.Animations.Count != imported.Length)
            throw new InvalidDataException("Missing editor event source.");
        foreach (var saved in result.Animations)
        {
            var events = result.CreateAnimationEvents(saved);
            if (saved.ImportedCurves.Count != 0)
            {
                var rebuilt = Unilacrum.Editor.AnimationClipExporter.Create(saved, link =>
                    link.Guid == guid && link.FileId == id && link.Type == 3 ? avatar : null);
                try
                {
                    if (rebuilt.isLooping != clip.isLooping || rebuilt.length != clip.length)
                        throw new InvalidDataException($"Changed {clip.name} duration {clip.length} to {rebuilt.length} or loop flag.");
                    events = rebuilt.events;
                }
                finally { UnityEngine.Object.DestroyImmediate(rebuilt); }
            }
            if (events.Length != expected.Length)
                throw new InvalidDataException("Editor event count changed.");
            for (int i = 0; i < events.Length; i++)
            {
                var a = expected[i];
                var b = events[i];
                if (a.time != b.time || a.functionName != b.functionName || a.stringParameter != b.stringParameter ||
                    a.floatParameter != b.floatParameter || a.intParameter != b.intParameter ||
                    a.messageOptions != b.messageOptions || a.objectReferenceParameter != b.objectReferenceParameter)
                    throw new InvalidDataException($"Editor event mismatch {clip.name} {i}.");
            }
        }
    }

    private static void VerifyEvents()
    {
        VerifyTrackSelection("NoKeys", 0);
        var clips = Clips("Assets/Signals.fbx");
        using var input = File.OpenRead("Signals.ulac");
        var scene = ScenePackage.Read(input);
        var avatar = AssetDatabase.LoadAssetAtPath<Avatar>("Assets/Human.fbx");
        if (!avatar || !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(avatar, out string guid, out long id))
            throw new InvalidDataException("Missing event object.");
        using (var unresolved = UnityScene.Export(scene))
        {
            bool rejected = false;
            try { unresolved.CreateAnimationEvents(scene.Animations.First()); }
            catch (InvalidOperationException) { rejected = true; }
            if (!rejected) throw new InvalidDataException("Unresolved event object was silently discarded.");
        }
        using var result = UnityScene.Export(scene, null, null, null, link =>
            link.Guid == guid && link.FileId == id && link.Type == 3 ? avatar : null);
        if (clips.Length != 4 || result.Animations.Count != clips.Length)
            throw new InvalidDataException("Missing event clips.");
        foreach (var animation in result.Animations)
        {
            var clip = clips.Single(c => c.name == animation.Name);
            Check(animation.Duration, clip.length, TransformTolerance, animation.Name + " event clip duration");
            if (animation.Name == "Late" || animation.Name == "Early")
            {
                var clone = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Signals.fbx"));
                try
                {
                    var (arm, _, _) = FindTargets(clone);
                    var (restored, _, _) = FindTargets(result.Roots.Single());
                    foreach (float time in new[] { .24f, .61f })
                    {
                        clip.SampleAnimation(clone, time);
                        result.SampleAnimation(animation, time);
                        Check(Vector3.Distance(arm.localPosition, restored.localPosition), 0, TransformTolerance, "event tail");
                    }
                }
                finally { UnityEngine.Object.DestroyImmediate(clone); }
            }
            var imported = Unilacrum.Editor.AnimationCurveImporter.Import(clip);
            if (imported.ImportedCurves.Count != AnimationUtility.GetCurveBindings(clip).Length)
                throw new InvalidDataException("Standalone imported curve count changed.");
            VerifyEditorEvents(clip, imported);
            var expected = clip.events;
            var actual = result.CreateAnimationEvents(animation);
            if (expected.Length != 7 || actual.Length != expected.Length ||
                expected.Count(e => e.objectReferenceParameter == avatar) != 1)
                throw new InvalidDataException("Missing events or referenced object.");
            for (int i = 0; i < expected.Length; i++)
            {
                var a = expected[i];
                var b = actual[i];
                Check(b.time, a.time, TransformTolerance, "event time");
                Check(b.floatParameter, a.floatParameter, TransformTolerance, "event float");
                if (a.functionName != b.functionName || a.intParameter != b.intParameter ||
                    a.stringParameter != b.stringParameter || a.messageOptions != b.messageOptions ||
                    a.objectReferenceParameter != b.objectReferenceParameter)
                    throw new InvalidDataException($"Event mismatch {animation.Name} {i} {a.functionName}/{b.functionName}.");
            }
        }
        NumericChecks.Report("events");
        Debug.Log("EVENTS_OK");
    }

    private static void VerifySplit()
    {
        const string path = "Assets/Split.fbx";
        var clips = Clips(path);
        using var input = File.OpenRead("Split.ulac");
        using var result = UnityScene.Export(ScenePackage.Read(input));
        if (clips.Length != 4 || !result.Animations.Select(c => c.Name).SequenceEqual(new[] { "Early", "Late", "Still", "Outside" }))
            throw new InvalidDataException("Expected four slices in metadata order.");
        var clone = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path));
        try
        {
            var (arm, skin, shape) = FindTargets(clone);
            var (restored, renderer, index) = FindTargets(result.Roots.Single());
            foreach (var animation in result.Animations)
            {
                var clip = clips.Single(c => c.name == animation.Name);
                if (animation.TakeName != "Motion" || animation.LoopTime != clip.isLooping ||
                    animation.LoopTime != (animation.Name == "Early"))
                    throw new InvalidDataException("Wrong source take or loop setting.");
                Check(animation.Duration, clip.length, TransformTolerance, "duration");
                if (animation.Name is "Still" or "Outside")
                {
                    Check(animation.StartTime, animation.Name == "Still" ? 1.4 : 65d / 30, TransformTolerance, "empty start");
                    if (!clip.empty || animation.Transforms.Count != 0 || animation.BlendShapes.Count != 0)
                        throw new InvalidDataException("Zero-frame slice should be empty.");
                    continue;
                }
                Check(animation.StartTime, animation.Name == "Early" ? 25d / 30 : 1.6, TransformTolerance, "start");
                foreach (float time in new[] { 0, clip.length / 2, clip.length })
                {
                    clip.SampleAnimation(clone, time);
                    result.SampleAnimation(animation, time);
                    Check(Vector3.Distance(arm.localPosition, restored.localPosition), 0, TransformTolerance, "split position");
                    Check(Quaternion.Angle(arm.localRotation, restored.localRotation), 0, RotationTolerance, "split rotation");
                    Check(Vector3.Distance(arm.localScale, restored.localScale), 0, TransformTolerance, "split scale");
                    Check(skin.GetBlendShapeWeight(shape), renderer.GetBlendShapeWeight(index), WeightTolerance, "split weight");
                }
            }
        }
        finally { UnityEngine.Object.DestroyImmediate(clone); }
        Debug.Log("CLIP_SELECTION_OK");
    }

    private static (Transform Arm, SkinnedMeshRenderer Skin, int Shape) FindTargets(GameObject root)
    {
        var arm = root.GetComponentsInChildren<Transform>(true).Single(node => node.name == "Arm");
        var skin = root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Single();
        if (!skin.sharedMesh) throw new InvalidDataException("Missing animated mesh.");
        int shape = skin.sharedMesh.GetBlendShapeIndex("Raise");
        if (shape < 0) throw new InvalidDataException("Missing Raise blend shape.");
        return (arm, skin, shape);
    }

    private static void Check(double actual, double expected, float tolerance, string field)
    {
        if (NumericChecks.Differs(Math.Abs(actual - expected), tolerance))
            throw new InvalidDataException($"Mismatched {field}: expected {expected}, got {actual}.");
    }
}
