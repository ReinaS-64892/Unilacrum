using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using N = System.Numerics;

namespace Unilacrum.Editor
{
    /// <summary>Samples the public Animator curves of an imported Humanoid clip.</summary>
    public static class HumanMotionImporter
    {
        /// <summary>Creates a pose-only animation on the imported clip's local time grid.</summary>
        public static SceneAnimation Import(AnimationClip clip) => Import(clip, true);

        public static SceneAnimation Import(AnimationClip clip, bool preserveCurves)
        {
            if (!clip) throw new ArgumentNullException(nameof(clip));
            double duration = clip.length;
            // The length reported by Unity is single precision. Avoid duplicating the last frame.
            double frames = Math.Round(duration * clip.frameRate);
            if (clip.frameRate > 0 && (float)(frames / clip.frameRate) == clip.length)
                duration = frames / clip.frameRate;
            var grid = new SceneAnimation(clip.name, 0, duration, clip.frameRate,
                Array.Empty<TransformTrack>(), null, "", clip.isLooping);
            return grid.WithHumanMotion(Read(clip, grid, preserveCurves));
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
                .Where(b => b.type == typeof(Animator) && b.path == "")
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
            return new SceneHumanMotion(names, samples, curves.Select(pair => ReadCurve(pair.Key, pair.Value)));
        }

        private static AnimatorCurve ReadCurve(string name, AnimationCurve curve)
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

        private sealed class Channels
        {
            private readonly AnimationCurve[] curves;
            public Channels(Dictionary<string, AnimationCurve> source, string prefix)
            {
                curves = new[] { "T.x", "T.y", "T.z", "Q.x", "Q.y", "Q.z", "Q.w" }
                    .Select(s => source.TryGetValue(prefix + s, out var c) ? c :
                        throw new InvalidDataException("Missing Humanoid channel " + prefix + s)).ToArray();
            }

            public N.Vector3 Position(float t) => new N.Vector3(
                curves[0].Evaluate(t), curves[1].Evaluate(t), curves[2].Evaluate(t));

            public N.Quaternion Rotation(float t) => N.Quaternion.Normalize(new N.Quaternion(
                curves[3].Evaluate(t), curves[4].Evaluate(t), curves[5].Evaluate(t), curves[6].Evaluate(t)));
        }
    }
}
