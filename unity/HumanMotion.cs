// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Animations;
using System.Runtime.CompilerServices;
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

        // Animator IK goal axes differ from the axes of the imported Animator curves.
        private static Quaternion CurveAxes(HumanGoal goal) => goal switch
        {
            HumanGoal.LeftHand => Quaternion.AngleAxis(90, Vector3.up) * new Quaternion(0, 0, 1, 0),
            HumanGoal.RightHand => Quaternion.AngleAxis(-90, Vector3.up),
            HumanGoal.LeftFoot or HumanGoal.RightFoot => new Quaternion(-.5f, .5f, -.5f, .5f),
            _ => throw new ArgumentOutOfRangeException(nameof(goal))
        };

        private static readonly HumanBodyBones[] GoalBones =
        {
            HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot, HumanBodyBones.LeftHand, HumanBodyBones.RightHand
        };

        private sealed class GoalBindings
        {
            private readonly Avatar avatar;
            private readonly Transform[] Bones = new Transform[4];
            private readonly Quaternion[] Offsets = new Quaternion[4];
            private readonly float[] Heights;

            public bool Matches(Animator animator)
            {
                if (avatar != animator.avatar) return false;
                for (int i = 0; i < Bones.Length; i++)
                    if (!Bones[i] || Bones[i] != animator.GetBoneTransform(GoalBones[i])) return false;
                return true;
            }

            public GoalBindings(Animator animator)
            {
                avatar = animator.avatar;
                Heights = new[] { animator.leftFeetBottomHeight, animator.rightFeetBottomHeight, 0f, 0f };
                var handles = new TransformStreamHandle[4];
                for (int i = 0; i < Bones.Length; i++)
                {
                    Bones[i] = animator.GetBoneTransform(GoalBones[i]);
                    handles[i] = animator.BindStreamTransform(Bones[i]);
                }
                AnimationStream stream = default;
                if (!animator.OpenAnimationStream(ref stream))
                    throw new InvalidOperationException("Cannot open the Humanoid animation stream.");
                try
                {
                    var human = stream.AsHuman();
                    for (int i = 0; i < Bones.Length; i++)
                    {
                        var goal = human.GetGoalRotationFromPose((AvatarIKGoal)i);
                        Offsets[i] = Quaternion.Inverse(handles[i].GetRotation(stream)) * goal;
                    }
                }
                finally { animator.CloseAnimationStream(ref stream); }
            }

            public void Read(HumanPose body, float scale, SceneHumanGoal[] goals)
            {
                var inverse = Quaternion.Inverse(body.bodyRotation);
                for (int i = 0; i < goals.Length; i++)
                {
                    var orientation = Bones[i].rotation * Offsets[i];
                    var point = Bones[i].position + orientation * (Vector3.down * Heights[i]);
                    var p = inverse * (point / scale - body.bodyPosition);
                    var q = (inverse * orientation * CurveAxes((HumanGoal)i)).normalized;
                    goals[i] = new SceneHumanGoal(new N.Vector3(p.x, p.y, p.z), new N.Quaternion(q.x, q.y, q.z, q.w));
                }
            }
        }

        /// <summary>Converts a saved goal into world-space Animator IK coordinates for the given body pose.</summary>
        public static Pose GetIKGoal(SceneHumanPose body, HumanGoal goal, float humanScale)
        {
            if (body == null) throw new ArgumentNullException(nameof(body));
            if (!float.IsFinite(humanScale) || humanScale <= 0) throw new ArgumentOutOfRangeException(nameof(humanScale));
            var target = body.GetGoal(goal);
            var v = target.Position;
            var r = target.Rotation;
            var p = body.BodyPosition;
            var q = body.BodyRotation;
            var rotation = new Quaternion(q.X, q.Y, q.Z, q.W);
            return new Pose((new Vector3(p.X, p.Y, p.Z) + rotation * new Vector3(v.X, v.Y, v.Z)) * humanScale,
                rotation * new Quaternion(r.X, r.Y, r.Z, r.W) * Quaternion.Inverse(CurveAxes(goal)));
        }

        private static readonly ConditionalWeakTable<Animator, GoalBindings> Bindings = new();

        /// <summary>Samples local bone tracks on the exported skeleton and restores each animated transform.</summary>
        public static SceneHumanMotion Capture(ExportResult source, string rootId, SceneAnimation clip)
            => Capture(source, rootId, clip, true);

        public static SceneHumanMotion Capture(ExportResult source, string rootId, SceneAnimation clip, bool includeGoals)
        {
            if (clip == null) throw new ArgumentNullException(nameof(clip));
            var animator = GetAnimator(source, rootId);
            var names = HumanTrait.MuscleName;
            if ((long)clip.SampleCount * (7 + names.Length + (includeGoals ? 28 : 0)) * sizeof(float) > 16 * 1024 * 1024)
                throw new InvalidOperationException("Human motion samples exceed 16 MiB.");
            using var handler = new HumanPoseHandler(animator.avatar, animator.transform);
            GoalBindings bindings = null;
            if (includeGoals)
            {
                if (Bindings.TryGetValue(animator, out var cached) && !cached.Matches(animator))
                    Bindings.Remove(animator);
                bindings = Bindings.GetValue(animator, a => new GoalBindings(a));
            }
            var goals = includeGoals ? new SceneHumanGoal[4] : Array.Empty<SceneHumanGoal>();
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
                    bindings?.Read(pose, animator.humanScale, goals);
                    var p = pose.bodyPosition;
                    var q = pose.bodyRotation;
                    samples[i] = new SceneHumanPose(new N.Vector3(p.x, p.y, p.z),
                        new N.Quaternion(q.x, q.y, q.z, q.w), pose.muscles, goals);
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

        /// <summary>Seeks from a fixed world-space origin, scaling displacement for the target Avatar.</summary>
        public static void ApplyPlayback(ExportResult target, string rootId, SceneAnimation clip,
            double elapsed, Pose origin)
        {
            if (clip == null) throw new ArgumentNullException(nameof(clip));
            var animator = GetAnimator(target, rootId);
            var (time, cycles) = clip.PlaybackTime(elapsed);
            Pose Root(double t)
            {
                var sample = clip.SampleHumanRoot(t);
                var p = sample.Position;
                var q = sample.Rotation;
                return new Pose(new Vector3(p.X, p.Y, p.Z) * animator.humanScale,
                    new Quaternion(q.X, q.Y, q.Z, q.W));
            }
            var delta = Root(time);
            if (cycles != 0)
                delta = ExportResult.Compose(ExportResult.Repeat(Root(clip.Duration), cycles), delta);
            var world = ExportResult.Compose(origin, delta);
            Apply(target, rootId, clip, time);
            animator.transform.SetPositionAndRotation(world.position, world.rotation);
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
