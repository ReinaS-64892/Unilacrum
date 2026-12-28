// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Numerics;
using F = Unilacrum.SnapshotField;

namespace Unilacrum.AssetBundle
{
    public static partial class HumanoidRigBuilder
    {
        // Calibrated with AvatarBuilder on synthetic T poses. A muscle's zero
        // position is generally NOT the T pose. The neutral swing is expressed
        // in avatar space as a tangent of the half angle (quaternion xyz / w).
        readonly struct MuscleFrame
        {
            internal readonly Vector3 Guide, Sign, Min, Max;
            internal readonly Quaternion Neutral;

            internal MuscleFrame(Vector3 guide, Vector3 sign, Vector3 min, Vector3 max, Vector3 swing = default)
            {
                Guide = guide;
                Sign = sign;
                Min = min;
                Max = max;
                Neutral = Quaternion.Normalize(new Quaternion(swing, 1));
            }
        }

        static MuscleFrame Frame(string slot)
        {
            int side = slot.StartsWith("Left", StringComparison.Ordinal) ? 1 : -1;
            string part = slot.StartsWith("Right", StringComparison.Ordinal) ? slot.Substring(5) :
                side == 1 ? slot.Substring(4) : slot;
            Vector3 right = Vector3.UnitX, up = Vector3.UnitY, forward = Vector3.UnitZ;
            switch (part)
            {
                case "Hips": case "Spine": case "Chest": case "Neck": case "Head":
                    return new(-right, Vector3.One, new(-40), new(40));
                case "UpperChest":
                    return new(-right, Vector3.One, new(-20), new(20));
                case "Eye":
                    return new(right, new(1, side, -1), new(0, -20, -10), new(0, 20, 15));
                case "Jaw":
                    return new(right, new(1, 1, -1), new(0, -10, -10), new(0, 10, 10), new(.09f, 0, 0));
                case "Shoulder":
                    return new(forward, new(1, 1, -side), new(0, -15, -15), new(0, 15, 30));
                case "UpperArm":
                    return new(forward, new(side, 1, -side), new(-90, -100, -60), new(90, 100, 100),
                        side * new Vector3(0, .268f, .364f));
                case "LowerArm":
                    return new(up, new(side, 1, -side), new(-90, 0, -80), new(90, 0, 80), new(0, side * .839f, 0));
                case "Hand":
                    return new(forward, new(1, 1, -side), new(0, -40, -80), new(0, 40, 80));
                case "UpperLeg":
                    return new(right, new(side, side, 1), new(-60, -60, -90), new(60, 60, 50), new(-.268f, 0, 0));
                case "LowerLeg":
                    return new(right, new(side, 1, -1), new(-90, 0, -80), new(90, 0, 80), new(.839f, 0, 0));
                case "Foot":
                    return new(right, new(1, side, 1), new(0, -30, -50), new(0, 30, 50));
                case "Toes":
                    return new(right, Vector3.One, new(0, 0, -50), new(0, 0, 50));
                case "ThumbProximal":
                    return new(up, new(-side, -1, side), new(0, -25, -20), new(0, 25, 20),
                        side * new Vector3(0, .125f, .125f));
                case "ThumbIntermediate": case "ThumbDistal":
                    return new(up, new(-side, 1, side), new(0, 0, -40), new(0, 0, 35), new(0, -.2f * side, 0));
            }
            if (!part.EndsWith("Proximal", StringComparison.Ordinal))
                return new(forward, new(-side, 1, -side), new(0, 0, -45), new(0, 0, 45), new(0, 0, .33f * side));
            float spread = part switch
            {
                "IndexProximal" => .08f, "MiddleProximal" => .04f,
                "RingProximal" => -.04f, "LittleProximal" => -.08f,
                _ => throw new ArgumentException("Unknown finger.")
            };
            float limit = Math.Abs(spread) > .05f ? 20 : 7.5f;
            return new(forward, new(-side, -Math.Sign(spread), -side), new(0, -limit, -50), new(0, limit, 50),
                side * new Vector3(0, spread, .3f));
        }

        static Quaternion Basis(Vector3 x, Vector3 y, Vector3 z)
        {
            var basis = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
            return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(basis));
        }

        static Quaternion Orientation(Vector3 direction, Vector3 guide)
        {
            if (direction.LengthSquared() < 1e-12f) return Quaternion.Identity;
            var x = Vector3.Normalize(direction);
            var y = Vector3.Cross(guide, x);
            if (y.LengthSquared() < 1e-12f)
                y = Vector3.Cross(Math.Abs(x.Z) < .9f ? Vector3.UnitZ : Vector3.UnitY, x);
            y = Vector3.Normalize(y);
            return Basis(x, y, Vector3.Cross(x, y));
        }

        // Select anatomical successors explicitly. In particular the head, foot
        // and hand do not point at the first eye, toe or finger in the file.
        static (Vector3 direction, float length) Segment(string slot, Dictionary<string, Vector3> points)
        {
            Vector3 origin = points[slot];
            string side = slot.StartsWith("Left", StringComparison.Ordinal) ? "Left" :
                slot.StartsWith("Right", StringComparison.Ordinal) ? "Right" : "";
            string part = slot.Substring(side.Length);
            string? next = part switch
            {
                "Hips" => "Spine",
                "Spine" when points.ContainsKey("Chest") => "Chest",
                "Chest" when points.ContainsKey("UpperChest") => "UpperChest",
                "Spine" or "Chest" or "UpperChest" => points.ContainsKey("Neck") ? "Neck" : "Head",
                "Neck" => "Head",
                "Shoulder" => side + "UpperArm",
                "UpperArm" => side + "LowerArm",
                "LowerArm" => side + "Hand",
                "UpperLeg" => side + "LowerLeg",
                "LowerLeg" => side + "Foot",
                _ when part.EndsWith("Proximal", StringComparison.Ordinal) => slot.Replace("Proximal", "Intermediate"),
                _ when part.EndsWith("Intermediate", StringComparison.Ordinal) => slot.Replace("Intermediate", "Distal"),
                _ => null
            };
            if (next != null && points.TryGetValue(next, out var target))
                return (target - origin, Vector3.Distance(target, origin));
            switch (part)
            {
                case "Head":
                    if (points.TryGetValue("Neck", out var neck)) return (Vector3.UnitY, Vector3.Distance(origin, neck));
                    if (points.TryGetValue("UpperChest", out var top)) return (Vector3.UnitY, Vector3.Distance(origin, top) / 2);
                    if (points.TryGetValue("Chest", out var chest)) return (Vector3.UnitY, Vector3.Distance(origin, chest) / 4);
                    return (Vector3.UnitY, Vector3.Distance(origin, points["Spine"]) / 16);
                case "Eye": case "Jaw": return (Vector3.UnitZ, .1f);
                case "Foot": return (-Vector3.UnitY, Math.Abs(origin.Y));
                case "Toes": return (Vector3.UnitZ, Vector3.Distance(origin, points[side + "Foot"]) * .25f);
                case "Hand":
                    var forearm = origin - points[side + "LowerArm"];
                    return (forearm, forearm.Length() * .25f);
                default:
                    var prev = part.EndsWith("Distal", StringComparison.Ordinal)
                        ? slot.Replace("Distal", "Intermediate") : slot.Replace("Intermediate", "Proximal");
                    if (prev == slot || !points.TryGetValue(prev, out var start)) return (Vector3.Zero, 1);
                    return (origin - start, Vector3.Distance(origin, start) * .5625f);
            }
        }

        internal readonly struct JointAxes
        {
            internal readonly Quaternion Pre, Post;
            internal readonly Vector3 Sign, Min, Max;
            internal readonly float Length;

            internal JointAxes(Quaternion pre, Quaternion post, Vector3 sign, Vector3 min, Vector3 max, float length)
            {
                Pre = pre;
                Post = post;
                Sign = sign;
                Min = min;
                Max = max;
                Length = length;
            }

            internal F Snapshot() => Group("data", "Axes", Rot("m_PreQ", Pre), Rot("m_PostQ", Post), Vec("m_Sgn", Sign),
                Group("m_Limit", "Limit", Vec("m_Min", Min), Vec("m_Max", Max)),
                Float("m_Length", Length), UInt("m_Type", 1));
        }

        static JointAxes Axis(SceneHumanBone bone, Quaternion parentWorld, Quaternion jointWorld,
            Dictionary<string, Vector3> points)
        {
            string slot = bone.HumanName.Replace(" ", "");
            var frame = Frame(slot);
            var (direction, length) = Segment(slot, points);
            var basis = Orientation(direction, frame.Guide);
            // The same world-space frame expressed relative to the parent and
            // the joint cancels arbitrary FBX bone roll at the neutral pose.
            var pre = Quaternion.Normalize(Quaternion.Inverse(parentWorld) * frame.Neutral * basis);
            var post = Quaternion.Normalize(Quaternion.Inverse(jointWorld) * basis);
            const float radians = MathF.PI / 180;
            return new JointAxes(pre, post, frame.Sign, (bone.UseDefaultValues ? frame.Min : bone.Min) * radians,
                (bone.UseDefaultValues ? frame.Max : bone.Max) * radians, length);
        }
    }
}
