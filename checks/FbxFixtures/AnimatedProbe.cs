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

    public static void Verify()
    {
        VerifySharedShapes();
        var source = AssetDatabase.LoadAssetAtPath<GameObject>(SourcePath);
        if (!source) throw new InvalidDataException($"Could not load {SourcePath}.");
        var clip = AssetDatabase.LoadAllAssetsAtPath(SourcePath).OfType<AnimationClip>()
            .Single(asset => !asset.name.StartsWith("__preview__", StringComparison.Ordinal));
        if (clip.name != "Motion") throw new InvalidDataException($"Expected Motion, got '{clip.name}'.");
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
        VerifyProperties("MotionColors");
        VerifyProperties("MotionCam");
        VerifyProperties("MotionSensor");
        Debug.Log("ANIMATION_OK");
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
                else if (asset == "MotionLamp")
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
        foreach (string asset in new[] { "Masked", "MaskOnly" })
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
