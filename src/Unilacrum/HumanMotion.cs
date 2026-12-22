using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using MotionData = Unilacrum.Wire.Animation.Types.HumanMotion;

namespace Unilacrum
{
    public enum HumanGoal { LeftFoot, RightFoot, LeftHand, RightHand }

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

        public SceneHumanMotion(IEnumerable<string> muscleNames, IEnumerable<SceneHumanPose> samples)
        {
            MuscleNames = Array.AsReadOnly(muscleNames.ToArray());
            Samples = Array.AsReadOnly(samples.ToArray());
            if (MuscleNames.Count == 0 || MuscleNames.Any(string.IsNullOrWhiteSpace) ||
                MuscleNames.Distinct(StringComparer.Ordinal).Count() != MuscleNames.Count || Samples.Count == 0 ||
                Samples.Any(p => p == null || p.Muscles.Count != MuscleNames.Count || p.Goals.Count != Samples[0].Goals.Count))
                throw new InvalidDataException("Invalid human motion channels.");
        }

        internal MotionData ToWire()
        {
            var data = new MotionData { MuscleNames = { MuscleNames } };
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
            return new SceneHumanMotion(data.MuscleNames, samples);
        }
    }
}
