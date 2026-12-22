using System;
using System.Collections.Generic;
using UnityEngine;
using N = System.Numerics;

namespace Unilacrum.Unity
{
    /// <summary>Conversion between a Generic local pose on a mapped skeleton and portable Humanoid channels.</summary>
    public static class HumanMotion
    {
        private static Animator GetAnimator(ExportResult scene, string rootId)
        {
            if (scene == null) throw new ArgumentNullException(nameof(scene));
            if (!scene.IdMap.TryGetValue(rootId, out var root) || !root)
                throw new InvalidOperationException("Missing humanoid root.");
            var animator = root.GetComponent<Animator>();
            if (!animator || !animator.avatar || !animator.avatar.isValid || !animator.avatar.isHuman)
                throw new InvalidOperationException("A valid Humanoid Avatar is required.");
            return animator;
        }

        /// <summary>Samples local bone tracks on the exported skeleton and restores each animated transform.</summary>
        public static SceneHumanMotion Capture(ExportResult source, string rootId, SceneAnimation clip)
        {
            if (clip == null) throw new ArgumentNullException(nameof(clip));
            var animator = GetAnimator(source, rootId);
            var names = HumanTrait.MuscleName;
            if ((long)clip.SampleCount * (7 + names.Length) * sizeof(float) > 16 * 1024 * 1024)
                throw new InvalidOperationException("Human motion samples exceed 16 MiB.");
            using var handler = new HumanPoseHandler(animator.avatar, animator.transform);
            var pose = new HumanPose();
            var samples = new SceneHumanPose[clip.SampleCount];
            var tracks = new List<(TransformTrack Track, Transform Target, Vector3 Position, Quaternion Rotation, Vector3 Scale)>();
            foreach (var track in clip.Transforms)
            {
                if (!source.IdMap.TryGetValue(track.NodeId, out var obj) || !obj || !obj.transform.IsChildOf(animator.transform))
                    throw new InvalidOperationException("An animation target is outside the source skeleton.");
                var t = obj.transform;
                tracks.Add((track, t, t.localPosition, t.localRotation, t.localScale));
            }
            try
            {
                for (int i = 0; i < samples.Length; i++)
                {
                    foreach (var entry in tracks)
                    {
                        var local = entry.Track.Samples[i];
                        var v = local.Position;
                        var r = local.Rotation;
                        var s = local.Scale;
                        entry.Target.localPosition = new Vector3(v.X, v.Y, v.Z);
                        entry.Target.localRotation = new Quaternion(r.X, r.Y, r.Z, r.W);
                        entry.Target.localScale = new Vector3(s.X, s.Y, s.Z);
                    }
                    handler.GetHumanPose(ref pose);
                    var p = pose.bodyPosition;
                    var q = pose.bodyRotation;
                    samples[i] = new SceneHumanPose(new N.Vector3(p.x, p.y, p.z),
                        new N.Quaternion(q.x, q.y, q.z, q.w), pose.muscles);
                }
            }
            finally
            {
                foreach (var entry in tracks)
                {
                    entry.Target.localPosition = entry.Position;
                    entry.Target.localRotation = entry.Rotation;
                    entry.Target.localScale = entry.Scale;
                }
            }
            return new SceneHumanMotion(names, samples);
        }

        /// <summary>Applies the stored pose to a target Avatar using its own proportions and limits.</summary>
        public static void Apply(ExportResult target, string rootId, SceneAnimation clip, double time)
        {
            if (clip == null) throw new ArgumentNullException(nameof(clip));
            if (!double.IsFinite(time)) throw new ArgumentOutOfRangeException(nameof(time));
            var animator = GetAnimator(target, rootId);
            var sample = clip.SampleHumanPose(time);
            var channels = clip.HumanMotion.MuscleNames;
            var names = HumanTrait.MuscleName;
            var indices = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < names.Length; i++) indices.Add(names[i], i);
            var muscles = new float[names.Length];
            for (int i = 0; i < channels.Count; i++)
            {
                if (!indices.TryGetValue(channels[i], out int index))
                    throw new InvalidOperationException($"Unknown humanoid muscle '{channels[i]}'.");
                muscles[index] = sample.Muscles[i];
            }
            var p = sample.BodyPosition;
            var q = sample.BodyRotation;
            var pose = new HumanPose
            {
                bodyPosition = new Vector3(p.X, p.Y, p.Z),
                bodyRotation = new Quaternion(q.X, q.Y, q.Z, q.W),
                muscles = muscles
            };
            using var handler = new HumanPoseHandler(animator.avatar, animator.transform);
            handler.SetHumanPose(ref pose);
        }
    }
}
