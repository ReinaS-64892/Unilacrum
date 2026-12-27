// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using N = System.Numerics;

namespace Unilacrum.Editor
{
    /// <summary>Samples the public Animator curves of an imported Humanoid clip.</summary>
    public static class HumanMotionImporter
    {
        /// <summary>Creates a pose animation with events on the imported clip's local time grid.</summary>
        public static SceneAnimation Import(AnimationClip clip) => Import(clip, true);

        public static SceneAnimation Import(AnimationClip clip, bool preserveCurves) =>
            ImportAll(new[] { clip }, preserveCurves)[0];

        /// <summary>Imports Humanoid slices in order and captures each shared additive preview once.</summary>
        public static IReadOnlyList<SceneAnimation> ImportAll(IEnumerable<AnimationClip> clips, bool preserveCurves = true)
        {
            return AnimationCurveImporter.CaptureAll(clips, Capture);

            SceneAnimation Capture(AnimationClip source, SceneAnimation target)
            {
                var motion = Read(source, target, preserveCurves);
                var result = target.WithHumanMotion(motion);
                if (!preserveCurves) return result;
                var bindings = AnimationUtility.GetCurveBindings(source);
                // Pure pose clips already have every binding in SourceCurves.
                if (bindings.All(IsRootAnimator)) return result;
                var channels = motion.SourceCurves.ToDictionary(c => c.Name);
                return result.WithImportedCurves(bindings.Select(b => IsRootAnimator(b)
                    ? new BoundCurve(b.path, b.type.FullName, channels[b.propertyName], b.isDiscreteCurve)
                    : AnimationCurveImporter.ReadBinding(source, b)));
            }
        }

        private static bool IsRootAnimator(EditorCurveBinding binding) =>
            binding.type == typeof(Animator) && binding.path == "";

        /// <summary>Samples a single playable on a temporary copy of the Avatar's transform hierarchy.</summary>
        public static SceneAnimation ImportPlayback(AnimationClip clip, Animator rig)
        {
            if (!clip || !clip.humanMotion || !rig || !rig.avatar || !rig.avatar.isValid || !rig.avatar.isHuman)
                throw new InvalidDataException("Expected a Humanoid clip and Avatar.");
            var grid = AnimationCurveImporter.Grid(clip);
            var names = HumanTrait.MuscleName;
            if ((long)grid.SampleCount * (14 + names.Length) * sizeof(float) > 16 * 1024 * 1024)
                throw new InvalidDataException("Human playback samples exceed 16 MiB.");
            var roots = new SceneHumanRoot[grid.SampleCount];
            var poses = new SceneHumanPose[grid.SampleCount];
            var root = new GameObject(rig.name) { hideFlags = HideFlags.HideAndDontSave };
            var graph = PlayableGraph.Create();
            try
            {
                // Copy only transforms. No user scripts, renderers or controllers run on the sampling rig.
                void CopyChildren(Transform source, Transform parent)
                {
                    foreach (Transform child in source)
                    {
                        var copy = new GameObject(child.name).transform;
                        copy.SetParent(parent, false);
                        copy.localPosition = child.localPosition;
                        copy.localRotation = child.localRotation;
                        copy.localScale = child.localScale;
                        CopyChildren(child, copy);
                    }
                }
                CopyChildren(rig.transform, root.transform);
                var animator = root.AddComponent<Animator>();
                animator.avatar = rig.avatar;
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                animator.applyRootMotion = true;
                animator.fireEvents = false;
                var playable = AnimationClipPlayable.Create(graph, clip);
                AnimationPlayableOutput.Create(graph, "Root motion", animator).SetSourcePlayable(playable);
                graph.Play();
                using var handler = new HumanPoseHandler(animator.avatar, animator.transform);
                var pose = new HumanPose();
                for (int i = 0; i < poses.Length; i++)
                {
                    playable.SetTime(i == poses.Length - 1 ? clip.length : i / grid.FrameRate);
                    graph.Evaluate(0);
                    var position = root.transform.position;
                    var rotation = root.transform.rotation;
                    var offset = position / animator.humanScale;
                    roots[i] = new SceneHumanRoot(new N.Vector3(offset.x, offset.y, offset.z),
                        new N.Quaternion(rotation.x, rotation.y, rotation.z, rotation.w));
                    // GetHumanPose reports world coordinates. Isolate the local pose for retargeting.
                    root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                    handler.GetHumanPose(ref pose);
                    root.transform.SetPositionAndRotation(position, rotation);
                    var p = pose.bodyPosition;
                    var q = pose.bodyRotation;
                    poses[i] = new SceneHumanPose(new N.Vector3(p.x, p.y, p.z),
                        new N.Quaternion(q.x, q.y, q.z, q.w), pose.muscles);
                }
                return grid.WithHumanMotion(new SceneHumanMotion(names, poses, Array.Empty<AnimatorCurve>(), roots));
            }
            finally
            {
                graph.Destroy();
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        /// <summary>Samples an imported clip for an existing animation of the same duration.</summary>
        public static SceneHumanMotion Read(AnimationClip clip, SceneAnimation grid) => Read(clip, grid, true);

        public static SceneHumanMotion Read(AnimationClip clip, SceneAnimation grid, bool preserveCurves)
        {
            if (!clip) throw new ArgumentNullException(nameof(clip));
            if (grid == null) throw new ArgumentNullException(nameof(grid));
            if (!clip.humanMotion || Math.Abs(grid.Duration - clip.length) > 1e-6 * Math.Max(1, grid.Duration))
                throw new InvalidDataException("Expected a Humanoid clip matching the animation duration.");

            var curves = AnimationUtility.GetCurveBindings(clip)
                .Where(IsRootAnimator)
                .ToDictionary(b => b.propertyName, b => AnimationUtility.GetEditorCurve(clip, b));
            var names = HumanTrait.MuscleName;
            var muscles = new AnimationCurve[names.Length];
            for (int i = 0; i < names.Length; i++)
            {
                if (curves.TryGetValue(names[i], out muscles[i])) continue;
                curves.TryGetValue(SceneHumanMotion.MuscleBinding(names[i]), out muscles[i]);
            }

            var goalNames = Enum.GetNames(typeof(HumanGoal));
            bool hasGoals = goalNames.Any(n => curves.Keys.Any(k =>
                k.StartsWith(n + "T.", StringComparison.Ordinal) || k.StartsWith(n + "Q.", StringComparison.Ordinal)));
            int count = hasGoals ? goalNames.Length : 0;
            if ((long)grid.SampleCount * (7 + names.Length + 7 * count) * sizeof(float) > 16 * 1024 * 1024)
                throw new InvalidDataException("Human motion samples exceed 16 MiB.");

            var root = new Channels(curves, "Root");
            var targets = goalNames.Take(count).Select(n => new Channels(curves, n)).ToArray();
            var goals = new SceneHumanGoal[count];
            var values = new float[names.Length];
            var samples = new SceneHumanPose[grid.SampleCount];
            for (int i = 0; i < samples.Length; i++)
            {
                float time = i == samples.Length - 1 ? clip.length : (float)(i / grid.FrameRate);
                for (int j = 0; j < values.Length; j++)
                    values[j] = muscles[j]?.Evaluate(time) ?? 0f;
                for (int j = 0; j < count; j++)
                    goals[j] = new SceneHumanGoal(targets[j].Position(time), targets[j].Rotation(time));
                samples[i] = new SceneHumanPose(root.Position(time), root.Rotation(time), values, goals);
            }
            if (!preserveCurves) return new SceneHumanMotion(names, samples);
            return new SceneHumanMotion(names, samples, curves.Select(pair => AnimationCurveImporter.ReadCurve(pair.Key, pair.Value)));
        }

        private sealed class Channels
        {
            private readonly AnimationCurve[] curves;
            public Channels(Dictionary<string, AnimationCurve> source, string prefix)
            {
                curves = new[] { "T.x", "T.y", "T.z", "Q.x", "Q.y", "Q.z", "Q.w" }
                    .Select(s => source.TryGetValue(prefix + s, out var c) ? c : null).ToArray();
                if (curves.All(c => c == null)) curves = null;
                else if (curves.Any(c => c == null)) throw new InvalidDataException("Incomplete Humanoid channels for " + prefix);
            }

            public N.Vector3 Position(float t) => curves == null ? N.Vector3.Zero : new N.Vector3(
                curves[0].Evaluate(t), curves[1].Evaluate(t), curves[2].Evaluate(t));

            public N.Quaternion Rotation(float t) => curves == null ? N.Quaternion.Identity : N.Quaternion.Normalize(new N.Quaternion(
                curves[3].Evaluate(t), curves[4].Evaluate(t), curves[5].Evaluate(t), curves[6].Evaluate(t)));
        }
    }

    /// <summary>Captures float curves exposed by Unity after importing a model.</summary>
    public static class AnimationCurveImporter
    {
        /// <summary>Captures public scalar curves and events without requiring a model hierarchy.</summary>
        public static SceneAnimation Import(AnimationClip clip) => ImportAll(new[] { clip })[0];

        /// <summary>Preserves shared take previews across slices of the same imported model.</summary>
        public static IReadOnlyList<SceneAnimation> ImportAll(IEnumerable<AnimationClip> clips) =>
            CaptureAll(clips, (clip, grid) => grid.WithImportedCurves(Read(clip)));

        internal static IReadOnlyList<SceneAnimation> CaptureAll(IEnumerable<AnimationClip> clips,
            Func<AnimationClip, SceneAnimation, SceneAnimation> capture)
        {
            var previews = new Dictionary<AnimationClip, SceneAnimation>();
            return clips.Select(clip => capture(clip, ImportGrid(clip, previews, capture))).ToArray();
        }

        private static SceneAnimation ImportGrid(AnimationClip clip,
            Dictionary<AnimationClip, SceneAnimation> previews, Func<AnimationClip, SceneAnimation, SceneAnimation> capture)
        {
            if (!clip) throw new ArgumentNullException(nameof(clip));
            var path = AssetDatabase.GetAssetPath(clip);
            var importer = string.IsNullOrEmpty(path) ? null : AssetImporter.GetAtPath(path) as ModelImporter;
            var slice = importer ? importer.clipAnimations.FirstOrDefault(c => c.name == clip.name) : null;
            double start = slice == null ? 0 : slice.firstFrame / (double)clip.frameRate;
            var animation = Grid(clip, true, start, slice?.takeName ?? "", ReadMask(slice));
            var settings = AnimationUtility.GetAnimationClipSettings(clip);
            if (settings.hasAdditiveReferencePose)
            {
                var source = settings.additiveReferencePoseClip;
                if (!source) throw new InvalidDataException("Missing additive reference clip.");
                SceneAnimation preview = null;
                if (source != clip && !previews.TryGetValue(source, out preview))
                {
                    // Preview keys retain absolute take times, even when the take starts after zero.
                    preview = capture(source, Grid(source, true));
                    previews.Add(source, preview);
                }
                double time = settings.additiveReferencePoseTime + (preview == null ? start : 0);
                double frame = slice != null && slice.hasAdditiveReferencePose
                    ? slice.additiveReferencePoseFrame : time * clip.frameRate;
                animation = animation.WithAdditiveReference(frame, preview);
            }
            return animation;
        }

        private static SceneAnimationMask ReadMask(ModelImporterClipAnimation slice)
        {
            if (slice == null) return null;
            var mask = new AvatarMask();
            try
            {
                slice.ConfigureMaskFromClip(ref mask);
                var body = Enumerable.Range(0, SceneAnimationMask.BodyPartCount)
                    .Select(i => mask.GetHumanoidBodyPartActive((AvatarMaskBodyPart)i)).ToArray();
                var mode = (AnimationMaskMode)slice.maskType;
                if (mode == AnimationMaskMode.None && mask.transformCount == 0 && body.All(b => b) && !slice.maskSource)
                    return null;
                long id = 0;
                string guid = null;
                if (slice.maskSource && !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(slice.maskSource, out guid, out id))
                    throw new InvalidDataException("Missing persistent AvatarMask reference.");
                var paths = Enumerable.Range(0, mask.transformCount)
                    .Select(i => (mask.GetTransformPath(i), mask.GetTransformActive(i) ? 1f : 0f));
                return new SceneAnimationMask(mode, body, paths, id, guid);
            }
            finally { UnityEngine.Object.DestroyImmediate(mask); }
        }

        internal static SceneAnimation Grid(AnimationClip clip, bool includePlaybackSettings = false,
            double start = 0, string take = "", SceneAnimationMask mask = null)
        {
            if (!clip) throw new ArgumentNullException(nameof(clip));
            double duration = clip.length;
            // The length reported by Unity is single precision. Avoid duplicating the last frame.
            double frames = Math.Round(duration * clip.frameRate);
            if (clip.frameRate > 0 && (float)(frames / clip.frameRate) == clip.length)
                duration = frames / clip.frameRate;
            // A sampled playable already incorporates phase and pose correction.
            var settings = AnimationUtility.GetAnimationClipSettings(clip);
            var root = new RootMotionSettings(settings.loopBlendOrientation, settings.loopBlendPositionY,
                settings.loopBlendPositionXZ, settings.keepOriginalOrientation, settings.keepOriginalPositionY,
                settings.keepOriginalPositionXZ, settings.orientationOffsetY, settings.level, settings.mirror, settings.heightFromFeet);
            return new SceneAnimation(clip.name, start, duration, clip.frameRate,
                Array.Empty<TransformTrack>(), null, take, clip.isLooping, null, null,
                clip.events.Select(e => ReadEvent(e, clip.length, duration)), mask, null, null,
                includePlaybackSettings ? root : null, includePlaybackSettings && settings.loopBlend,
                includePlaybackSettings ? settings.cycleOffset : 0).WithPlayback(clip.legacy, (ClipWrap)clip.wrapMode, ReadBounds(clip.localBounds));
        }

        private static SceneBounds ReadBounds(Bounds bounds)
        {
            static N.Vector3 V(Vector3 v) => new N.Vector3(v.x, v.y, v.z);
            return new SceneBounds(V(bounds.center), V(bounds.extents));
        }

        private static SceneAnimationEvent ReadEvent(AnimationEvent marker, float length, double duration)
        {
            string guid = null;
            long id = 0;
            int type = 3;
            var asset = marker.objectReferenceParameter;
            if (asset)
            {
                if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out guid, out id) ||
                    string.IsNullOrEmpty(guid) || id == 0)
                    throw new InvalidDataException($"Event '{marker.functionName}' requires a persistent asset reference.");
                if (AssetDatabase.IsNativeAsset(asset)) type = 2;
            }
            // A single-precision clip endpoint may lie just beyond the exact frame grid.
            double time = marker.time == length ? duration : marker.time;
            return new SceneAnimationEvent(time, marker.functionName, marker.stringParameter ?? "",
                marker.floatParameter, marker.intParameter, marker.messageOptions == SendMessageOptions.DontRequireReceiver,
                id, guid, type);
        }

        public static IReadOnlyList<BoundCurve> Read(AnimationClip clip)
        {
            if (!clip) throw new ArgumentNullException(nameof(clip));
            return AnimationUtility.GetCurveBindings(clip).Select(b => ReadBinding(clip, b)).ToArray();
        }

        internal static BoundCurve ReadBinding(AnimationClip clip, EditorCurveBinding binding) =>
            new BoundCurve(binding.path, binding.type.FullName,
                ReadCurve(binding.propertyName, AnimationUtility.GetEditorCurve(clip, binding)),
                binding.isDiscreteCurve);

        public static void Attach(SceneDocument scene, int index, AnimationClip clip)
        {
            if (!clip) throw new ArgumentNullException(nameof(clip));
            double duration = scene.Animations[index].Duration;
            if (Math.Abs(duration - clip.length) > 1e-6 * Math.Max(1, duration))
                throw new InvalidDataException("Expected a clip matching the animation duration.");
            var reference = scene.Animations[index].AdditiveReference;
            var settings = AnimationUtility.GetAnimationClipSettings(clip);
            if (settings.hasAdditiveReferencePose != (reference != null) ||
                reference != null && (!settings.additiveReferencePoseClip ||
                reference.UsesPreview != (settings.additiveReferencePoseClip != clip) ||
                Math.Abs(reference.Time - settings.additiveReferencePoseTime) > 1e-6 * Math.Max(1, Math.Abs(reference.Time))))
                throw new InvalidDataException("The additive reference does not match the animation.");
            scene.SetImportedCurves(index, Read(clip),
                reference?.UsesPreview == true ? Read(settings.additiveReferencePoseClip) : null);
            scene.SetPlayback(index, clip.legacy, (ClipWrap)clip.wrapMode, ReadBounds(clip.localBounds));
        }

        internal static AnimatorCurve ReadCurve(string name, AnimationCurve curve)
        {
            CurveWrap Wrap(WrapMode mode) => mode switch
            {
                WrapMode.Default => CurveWrap.Default,
                WrapMode.Once => CurveWrap.Once,
                WrapMode.Loop => CurveWrap.Loop,
                WrapMode.PingPong => CurveWrap.PingPong,
                WrapMode.ClampForever => CurveWrap.ClampForever,
                _ => throw new InvalidDataException("Unknown wrap mode.")
            };
            var keys = curve.keys.Select((k, i) =>
            {
                int mode = (AnimationUtility.GetKeyBroken(curve, i) ? 1 : 0) |
                    ((int)AnimationUtility.GetKeyLeftTangentMode(curve, i) << 1) |
                    ((int)AnimationUtility.GetKeyRightTangentMode(curve, i) << 9);
                return new AnimatorKey(k.time, k.value, k.inTangent, k.outTangent, mode,
                    (CurveWeights)k.weightedMode, k.inWeight, k.outWeight);
            });
            return new AnimatorCurve(name, keys, Wrap(curve.preWrapMode), Wrap(curve.postWrapMode));
        }
    }
}
