// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using MotionData = Unilacrum.Wire.Animation.Types.HumanMotion;

namespace Unilacrum
{
    public enum HumanGoal { LeftFoot, RightFoot, LeftHand, RightHand }

    /// <summary>Root displacement in human-scale units relative to the initial pose.</summary>
    public readonly struct SceneHumanRoot
    {
        public Vector3 Position { get; }
        public Quaternion Rotation { get; }

        public SceneHumanRoot(Vector3 position, Quaternion rotation)
        {
            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z) ||
                !(Math.Abs(rotation.LengthSquared() - 1) <= .0001f))
                throw new InvalidDataException("Invalid human root motion.");
            Position = position;
            Rotation = rotation;
        }
    }

    /// <summary>Animator IK curve values in normalized body space.</summary>
    public readonly struct SceneHumanGoal
    {
        public Vector3 Position { get; }
        public Quaternion Rotation { get; }

        public SceneHumanGoal(Vector3 position, Quaternion rotation)
        {
            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z) ||
                !(Math.Abs(rotation.LengthSquared() - 1) <= .0001f))
                throw new InvalidDataException("Invalid human IK goal.");
            Position = position;
            Rotation = rotation;
        }
    }

    /// <summary>Body position in human-scale units and normalized muscle coordinates.</summary>
    public sealed class SceneHumanPose
    {
        public Vector3 BodyPosition { get; }
        public Quaternion BodyRotation { get; }
        public IReadOnlyList<float> Muscles { get; }
        public IReadOnlyList<SceneHumanGoal> Goals { get; }

        public SceneHumanGoal GetGoal(HumanGoal goal)
        {
            if ((uint)goal >= 4) throw new ArgumentOutOfRangeException(nameof(goal));
            if (Goals.Count == 0) throw new InvalidOperationException("No IK goals in this pose.");
            return Goals[(int)goal];
        }

        public SceneHumanPose(Vector3 bodyPosition, Quaternion bodyRotation, IEnumerable<float> muscles)
            : this(bodyPosition, bodyRotation, muscles, Array.Empty<SceneHumanGoal>()) { }

        public SceneHumanPose(Vector3 bodyPosition, Quaternion bodyRotation, IEnumerable<float> muscles,
            IEnumerable<SceneHumanGoal> goals)
        {
            Goals = Array.AsReadOnly(goals.ToArray());
            if ((Goals.Count != 0 && Goals.Count != 4) || Goals.Any(g => g.Rotation == default))
                throw new InvalidDataException("Expected four initialized human IK goals.");
            BodyPosition = bodyPosition;
            BodyRotation = bodyRotation;
            Muscles = Array.AsReadOnly(muscles.ToArray());
            if (!float.IsFinite(bodyPosition.X) || !float.IsFinite(bodyPosition.Y) || !float.IsFinite(bodyPosition.Z) ||
                !(Math.Abs(bodyRotation.LengthSquared() - 1) <= .0001f) || !Muscles.All(float.IsFinite))
                throw new InvalidDataException("Invalid human pose.");
        }
    }

    /// <summary>Named muscle channels in the same order for every sample on the clip grid.</summary>
    public sealed class SceneHumanMotion
    {
        public IReadOnlyList<string> MuscleNames { get; }
        public IReadOnlyList<SceneHumanPose> Samples { get; }

        public IReadOnlyList<SceneHumanRoot> RootMotion { get; }
        public IReadOnlyList<AnimatorCurve> SourceCurves { get; }
        private readonly Dictionary<string, AnimatorCurve> bindings;
        private readonly AnimatorCurve?[] muscleCurves;

        public static string MuscleBinding(string name)
        {
            var parts = name.Split(new[] { ' ' }, 3);
            if (parts.Length == 3 && (parts[0] == "Left" || parts[0] == "Right") &&
                parts[1] is "Thumb" or "Index" or "Middle" or "Ring" or "Little")
                return $"{parts[0]}Hand.{parts[1]}.{parts[2]}";
            return name;
        }

        internal AnimatorCurve? FindCurve(string name) => bindings.TryGetValue(name, out var curve) ? curve : null;

        internal bool HasOmittedChannels { get; }

        internal SceneHumanPose Evaluate(double time)
        {
            float V(string name) => bindings.TryGetValue(name, out var curve) ? curve.Evaluate(time)
                : name.EndsWith("Q.w", StringComparison.Ordinal) ? 1f : 0f;
            Vector3 Position(string prefix) => new Vector3(V(prefix + "T.x"), V(prefix + "T.y"), V(prefix + "T.z"));
            Quaternion Rotation(string prefix) => Quaternion.Normalize(new Quaternion(
                V(prefix + "Q.x"), V(prefix + "Q.y"), V(prefix + "Q.z"), V(prefix + "Q.w")));
            var muscles = new float[muscleCurves.Length];
            for (int i = 0; i < muscles.Length; i++) muscles[i] = muscleCurves[i]?.Evaluate(time) ?? 0;
            var goals = new SceneHumanGoal[Samples[0].Goals.Count];
            for (int i = 0; i < goals.Length; i++)
            {
                string name = ((HumanGoal)i).ToString();
                goals[i] = new SceneHumanGoal(Position(name), Rotation(name));
            }
            return new SceneHumanPose(Position("Root"), Rotation("Root"), muscles, goals);
        }

        public SceneHumanMotion(IEnumerable<string> muscleNames, IEnumerable<SceneHumanPose> samples)
            : this(muscleNames, samples, Array.Empty<AnimatorCurve>()) { }

        public SceneHumanMotion(IEnumerable<string> muscleNames, IEnumerable<SceneHumanPose> samples,
            IEnumerable<AnimatorCurve> sourceCurves)
            : this(muscleNames, samples, sourceCurves, Array.Empty<SceneHumanRoot>()) { }

        public SceneHumanMotion(IEnumerable<string> muscleNames, IEnumerable<SceneHumanPose> samples,
            IEnumerable<AnimatorCurve> sourceCurves, IEnumerable<SceneHumanRoot> rootMotion)
        {
            MuscleNames = Array.AsReadOnly(muscleNames.ToArray());
            Samples = Array.AsReadOnly(samples.ToArray());
            if (MuscleNames.Count == 0 || MuscleNames.Any(string.IsNullOrWhiteSpace) ||
                MuscleNames.Distinct(StringComparer.Ordinal).Count() != MuscleNames.Count || Samples.Count == 0 ||
                Samples.Any(p => p == null || p.Muscles.Count != MuscleNames.Count || p.Goals.Count != Samples[0].Goals.Count))
                throw new InvalidDataException("Invalid human motion channels.");

            SourceCurves = Array.AsReadOnly(sourceCurves.ToArray());
            RootMotion = Array.AsReadOnly(rootMotion.ToArray());
            if (RootMotion.Count != 0 && (RootMotion.Count != Samples.Count ||
                RootMotion.Any(r => r.Rotation == default) || SourceCurves.Count != 0))
                throw new InvalidDataException("Expected one root displacement per local pose without absolute body curves.");
            bindings = new Dictionary<string, AnimatorCurve>(StringComparer.Ordinal);
            muscleCurves = new AnimatorCurve?[MuscleNames.Count];
            if (SourceCurves.Count == 0) return;
            foreach (var curve in SourceCurves)
                if (curve == null || !bindings.TryAdd(curve.Name, curve))
                    throw new InvalidDataException("Invalid or duplicate Humanoid binding.");
            for (int i = -1; i < Samples[0].Goals.Count; i++)
            {
                string prefix = i < 0 ? "Root" : ((HumanGoal)i).ToString();
                var suffixes = new[] { "T.x", "T.y", "T.z", "Q.x", "Q.y", "Q.z", "Q.w" };
                if (!suffixes.Any(s => bindings.ContainsKey(prefix + s)))
                {
                    HasOmittedChannels = true;
                    continue;
                }
                foreach (var suffix in suffixes)
                    if (!bindings.TryGetValue(prefix + suffix, out var channel) || channel.Keys.Count == 0)
                        throw new InvalidDataException("Missing Humanoid curve " + prefix + suffix);
            }
            for (int i = 0; i < MuscleNames.Count; i++)
                if (!bindings.TryGetValue(MuscleNames[i], out muscleCurves[i]))
                    bindings.TryGetValue(MuscleBinding(MuscleNames[i]), out muscleCurves[i]);
        }

        internal MotionData ToWire()
        {
            var data = new MotionData { MuscleNames = { MuscleNames } };
            data.SourceCurves.Add(SourceCurves.Select(c => c.ToWire()));
            foreach (var root in RootMotion)
            {
                var p = root.Position;
                var q = root.Rotation;
                data.RootMotion.Add(new[] { p.X, p.Y, p.Z, q.X, q.Y, q.Z, q.W });
            }
            foreach (var pose in Samples)
            {
                var p = pose.BodyPosition;
                var q = pose.BodyRotation;
                data.Samples.Add(new[] { p.X, p.Y, p.Z, q.X, q.Y, q.Z, q.W });
                data.Samples.Add(pose.Muscles);
                foreach (var goal in pose.Goals)
                {
                    var v = goal.Position;
                    var r = goal.Rotation;
                    data.Goals.Add(new[] { v.X, v.Y, v.Z, r.X, r.Y, r.Z, r.W });
                }
            }
            return data;
        }

        internal static SceneHumanMotion FromWire(MotionData data, int count)
        {
            int width = checked(7 + data.MuscleNames.Count);
            var values = data.Samples;
            var targets = data.Goals;
            if (values.Count != (long)width * count || (targets.Count != 0 && targets.Count != 28L * count))
                throw new InvalidDataException("Invalid human motion sample grid.");
            var samples = new SceneHumanPose[count];
            var muscles = new float[width - 7];
            var goals = new SceneHumanGoal[targets.Count == 0 ? 0 : 4];
            for (int i = 0; i < count; i++)
            {
                int k = i * width;
                for (int j = 0; j < muscles.Length; j++) muscles[j] = values[k + 7 + j];
                for (int j = 0; j < goals.Length; j++)
                {
                    int g = (i * 4 + j) * 7;
                    goals[j] = new SceneHumanGoal(new Vector3(targets[g], targets[g + 1], targets[g + 2]),
                        new Quaternion(targets[g + 3], targets[g + 4], targets[g + 5], targets[g + 6]));
                }
                samples[i] = new SceneHumanPose(new Vector3(values[k], values[k + 1], values[k + 2]),
                    new Quaternion(values[k + 3], values[k + 4], values[k + 5], values[k + 6]), muscles, goals);
            }
            var roots = data.RootMotion;
            if (roots.Count != 0 && roots.Count != 7L * count)
                throw new InvalidDataException("Invalid human root motion grid.");
            var motion = new SceneHumanRoot[roots.Count / 7];
            for (int i = 0; i < motion.Length; i++)
            {
                int k = i * 7;
                motion[i] = new SceneHumanRoot(new Vector3(roots[k], roots[k + 1], roots[k + 2]),
                    new Quaternion(roots[k + 3], roots[k + 4], roots[k + 5], roots[k + 6]));
            }
            return new SceneHumanMotion(data.MuscleNames, samples, data.SourceCurves.Select(AnimatorCurve.FromWire), motion);
        }
    }
}
