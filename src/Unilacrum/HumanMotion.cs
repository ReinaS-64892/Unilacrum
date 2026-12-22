using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using MotionData = Unilacrum.Wire.Animation.Types.HumanMotion;

namespace Unilacrum
{
    /// <summary>Body position in human-scale units and normalized muscle coordinates.</summary>
    public sealed class SceneHumanPose
    {
        public Vector3 BodyPosition { get; }
        public Quaternion BodyRotation { get; }
        public IReadOnlyList<float> Muscles { get; }

        public SceneHumanPose(Vector3 bodyPosition, Quaternion bodyRotation, IEnumerable<float> muscles)
        {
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
                Samples.Any(p => p == null || p.Muscles.Count != MuscleNames.Count))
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
            }
            return data;
        }

        internal static SceneHumanMotion FromWire(MotionData data, int count)
        {
            int width = checked(7 + data.MuscleNames.Count);
            var values = data.Samples;
            if (values.Count != (long)width * count)
                throw new InvalidDataException("Invalid human motion sample grid.");
            var samples = new SceneHumanPose[count];
            var muscles = new float[width - 7];
            for (int i = 0; i < count; i++)
            {
                int k = i * width;
                for (int j = 0; j < muscles.Length; j++) muscles[j] = values[k + 7 + j];
                samples[i] = new SceneHumanPose(new Vector3(values[k], values[k + 1], values[k + 2]),
                    new Quaternion(values[k + 3], values[k + 4], values[k + 5], values[k + 6]), muscles);
            }
            return new SceneHumanMotion(data.MuscleNames, samples);
        }
    }
}
