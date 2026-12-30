// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using F = Unilacrum.SnapshotField;

namespace Unilacrum.AssetBundle
{
    /// <summary>Experimental player rig built from an imported T-pose and the prefab hierarchy.</summary>
    public static partial class HumanoidRigBuilder
    {
        internal static readonly string[] Body = ("Hips LeftUpperLeg RightUpperLeg LeftLowerLeg RightLowerLeg LeftFoot RightFoot " +
            "Spine Chest UpperChest Neck Head LeftShoulder RightShoulder LeftUpperArm RightUpperArm " +
            "LeftLowerArm RightLowerArm LeftHand RightHand LeftToes RightToes LeftEye RightEye Jaw").Split(' ');
        static readonly string[] Required = ("Hips Spine Head LeftUpperLeg RightUpperLeg LeftLowerLeg RightLowerLeg " +
            "LeftFoot RightFoot LeftUpperArm RightUpperArm LeftLowerArm RightLowerArm LeftHand RightHand").Split(' ');
        static string[] Fingers(string side) => (from finger in "Thumb Index Middle Ring Little".Split(' ')
            from segment in "Proximal Intermediate Distal".Split(' ') select side + finger + segment).ToArray();

        static F Group(string name, string type, params F[] fields) => F.Group(name, type, fields);
        static F Offset(string name, string type, params F[] fields) => Group(name, "OffsetPtr", Group("data", type, fields));
        static F List(string name, string type, IEnumerable<F> items, string container = "vector") =>
            F.Group(name, container, items, type);
        static F Text(string key, string value) => F.Scalar(key, "string", value);
        static F Int(string key, int value) => F.Scalar(key, "int", value);
        static F UInt(string key, uint value) => F.Scalar(key, "uint", value);
        static F Flag(string key, bool value) => F.Scalar(key, "bool", value);
        static F Float(string key, float value) => F.Scalar(key, "float", value);
        static F Vec(string key, Vector3 v, string type = "float3") =>
            Group(key, type, Float("x", v.X), Float("y", v.Y), Float("z", v.Z));
        static F Rot(string key, Quaternion q, string type = "float4") =>
            Group(key, type, Float("x", q.X), Float("y", q.Y), Float("z", q.Z), Float("w", q.W));
        static F X(string key, Vector3 t, Quaternion q, Vector3 s) =>
            Group(key, "xform", Vec("t", t), Rot("q", q), Vec("s", s));
        static F Identity(string key) => X(key, Vector3.Zero, Quaternion.Identity, Vector3.One);
        static F Pose(string key, IEnumerable<F> items) => Offset(key, "SkeletonPose", List("m_X", "xform", items));
        static F Indices(string key, IEnumerable<int> items, bool fixedSize = false) =>
            List(key, "int", items.Select(i => Int("data", i)), fixedSize ? "staticvector" : "vector");
        static F Skeleton(string key, int[] parents, uint[] ids, F[] axes, int[]? axisIds = null) =>
            Offset(key, "Skeleton",
                List("m_Node", "Node", parents.Select((p, i) => Group("data", "Node",
                    Int("m_ParentId", p), Int("m_AxesId", axisIds?[i] ?? -1)))),
                List("m_ID", "uint", ids.Select(i => UInt("data", i))),
                List("m_AxesArray", "Axes", axes));

        static IEnumerable<F> Settings(SceneHumanDescription rig)
        {
            yield return Float("m_ArmTwist", rig.ArmTwist);
            yield return Float("m_ForeArmTwist", rig.ForeArmTwist);
            yield return Float("m_UpperLegTwist", rig.UpperLegTwist);
            yield return Float("m_LegTwist", rig.LegTwist);
            yield return Float("m_ArmStretch", rig.ArmStretch);
            yield return Float("m_LegStretch", rig.LegStretch);
            yield return Float("m_FeetSpacing", rig.FeetSpacing);
        }

        static F Description(SceneHumanoidAvatar rig)
        {
            var bones = List("m_Human", "HumanBone", rig.Human.Select(b => Group("data", "HumanBone",
                Text("m_BoneName", b.BoneName), Text("m_HumanName", b.HumanName),
                Group("m_Limit", "SkeletonBoneLimit", Vec("m_Min", b.Min, "Vector3"),
                    Vec("m_Max", b.Max, "Vector3"), Vec("m_Value", b.Center, "Vector3"),
                    Float("m_Length", b.AxisLength), Flag("m_Modified", !b.UseDefaultValues)))));
            var skeleton = List("m_Skeleton", "SkeletonBone", rig.Skeleton.Select(b => Group("data", "SkeletonBone",
                Text("m_Name", b.Name), Text("m_ParentName", b.ParentName), Vec("m_Position", b.Position, "Vector3"),
                Rot("m_Rotation", b.Rotation, "Quaternion"), Vec("m_Scale", b.Scale, "Vector3"))));
            return F.Group("m_HumanDescription", "HumanDescription", new[] { bones, skeleton }.Concat(Settings(rig))
                .Concat(new[] { Float("m_GlobalScale", rig.GlobalScale), Text("m_RootMotionBoneName", ""),
                    Flag("m_HasTranslationDoF", rig.TranslationDoF), Flag("m_HasExtraRoot", rig.HasExtraRoot),
                    Flag("m_SkeletonHasParents", rig.SkeletonHasParents) }));
        }

        // AvatarBuilder applies skeleton entries by name. Unmapped accessories can
        // share a name under different parents. Only the first one is targeted,
        // in description order. All other instances retain their model pose.
        static SceneSkeletonBone[] ReferencePose(SceneHumanoidAvatar rig, SceneSkeletonBone[] defaults)
        {
            var pose = (SceneSkeletonBone[])defaults.Clone();
            var first = new Dictionary<string, int>();
            for (int i = 0; i < pose.Length; i++)
            {
                var b = rig.Skeleton[i];
                first.TryAdd(b.Name, i);
                pose[first[b.Name]] = b;
            }
            return pose;
        }

        // Size of the player allocation, not the serialized fields. Derived from
        // varying one dimension at a time on synthetic AvatarBuilder skeletons.
        // Full nodes carry two aligned transforms, human nodes carry one. Each
        // enabled hand adds a table of 15 indices. The two tables pad separately.
        static uint AvatarSize(int nodes, int human, int axes, int hands) =>
            checked((uint)(832 + 116 * nodes + 64 * human + 96 * axes + 60 * hands +
                4 * (human % 4) + (nodes % 4 == 1 ? 16 : 0)));

        public static ObjectSnapshot Build(SceneDocument scene) =>
            Build(scene, scene.Roots.Single().HumanoidAvatar ?? throw new InvalidDataException("Missing Humanoid description."));

        // Use the same reference axes and scale for writing an Avatar and
        // converting animated model transforms into retargetable human poses.
        internal sealed class Calibration
        {
            internal readonly SceneNode[] Nodes;
            internal readonly int[] Parents;
            internal readonly string[] Paths;
            internal readonly SceneSkeletonBone[] Defaults, Reference;
            internal readonly Dictionary<string, int> Mapped;
            internal readonly Dictionary<int, JointAxes> Axes = new();
            internal readonly Matrix4x4[] World;
            internal readonly Quaternion[] Rotations;
            internal readonly float[] Masses;
            internal readonly Vector3 Center;
            internal readonly Quaternion Rotation;

            internal Calibration(SceneDocument scene, SceneHumanoidAvatar rig) : this(scene.Roots.Single(), rig) { }

            internal Calibration(SceneNode root, SceneHumanoidAvatar rig)
            {
                (Nodes, Parents, Paths) = rig.ResolveSkeletonAt(root);
                Defaults = rig.DefaultPose.Count != 0 ? rig.DefaultPose.ToArray() :
                    Nodes.Select((n, i) => new SceneSkeletonBone(rig.Skeleton[i].Name, n.LocalPosition, n.LocalRotation,
                        n.LocalScale, rig.Skeleton[i].ParentName)).ToArray();
                Reference = ReferencePose(rig, Defaults);
                var slots = Body.Concat(Fingers("Left")).Concat(Fingers("Right")).ToHashSet();
                Mapped = new Dictionary<string, int>();
                var joints = new Dictionary<int, SceneHumanBone>();
                foreach (var bone in rig.Human)
                {
                    string key = bone.HumanName.Replace(" ", "");
                    var candidates = Enumerable.Range(1, Nodes.Length - 1).Where(i => rig.Skeleton[i].Name == bone.BoneName).ToArray();
                    if (!slots.Contains(key) || candidates.Length != 1 || !Mapped.TryAdd(key, candidates[0]))
                        throw new InvalidDataException("Unknown or ambiguous human bone mapping.");
                    joints.Add(candidates[0], bone);
                }
                if (Required.Any(k => !Mapped.ContainsKey(k))) throw new InvalidDataException("Incomplete humanoid mapping.");
                // Reject crossed mappings before computing indices or collapsing helper bones.
                void Chain(params string[] order)
                {
                    int ancestor = -1;
                    foreach (string slot in order)
                    {
                        if (!Mapped.TryGetValue(slot, out int current)) continue;
                        int p = Parents[current];
                        while (p >= 0 && p != ancestor) p = Parents[p];
                        if (p != ancestor) throw new InvalidDataException("Invalid humanoid chain at " + slot);
                        ancestor = current;
                    }
                }
                Chain("Hips", "Spine", "Chest", "UpperChest", "Neck", "Head");
                Chain("Head", "Jaw");
                foreach (string side in new[] { "Left", "Right" })
                {
                    Chain("Hips", side + "UpperLeg", side + "LowerLeg", side + "Foot", side + "Toes");
                    Chain("Spine", side + "Shoulder", side + "UpperArm", side + "LowerArm", side + "Hand");
                    Chain("Head", side + "Eye");
                    var fingers = Fingers(side);
                    for (int j = 0; j < fingers.Length; j += 3)
                        Chain(side + "Hand", fingers[j], fingers[j + 1], fingers[j + 2]);
                }
                World = new Matrix4x4[Nodes.Length];
                Rotations = new Quaternion[Nodes.Length];
                for (int i = 0; i < Nodes.Length; i++)
                {
                    var b = Reference[i];
                    var local = Matrix4x4.CreateScale(b.Scale) * Matrix4x4.CreateFromQuaternion(b.Rotation) *
                        Matrix4x4.CreateTranslation(b.Position);
                    World[i] = i == 0 ? local : local * World[Parents[i]];
                    Rotations[i] = i == 0 ? b.Rotation : Quaternion.Normalize(Rotations[Parents[i]] * b.Rotation);
                }
                var points = Mapped.ToDictionary(p => p.Key, p => World[p.Value].Translation);
                foreach (var pair in joints)
                {
                    int index = pair.Key;
                    var parent = index == Mapped["Hips"] ? Quaternion.Identity : Rotations[Parents[index]];
                    Axes.Add(index, Axis(pair.Value, parent, Rotations[index], points));
                }
                Masses = BodyMass(points);
                (Center, Rotation) = BodyPose(Body.Select(k => points.TryGetValue(k, out var v) ? v : Vector3.Zero).ToArray(), Masses);
                if (!(Center.Y > 0) || !float.IsFinite(Center.Y))
                    throw new InvalidDataException("Invalid humanoid body height.");
            }
        }

        /// <summary>Resolve the edited avatar description against its source
        /// hierarchy, including skeleton nodes omitted from the final prefab.</summary>
        public static ObjectSnapshot Build(SceneDocument scene, SceneHumanoidAvatar rig) =>
            BuildForAnimator(scene.Roots.Single(), rig);

        public static ObjectSnapshot BuildForAnimator(SceneNode animatorRoot, SceneHumanoidAvatar rig)
        {
            var calibration = new Calibration(animatorRoot, rig);
            var nodes = calibration.Nodes;
            var parents = calibration.Parents;
            var paths = calibration.Paths;
            var mapped = calibration.Mapped;
            var ids = paths.Select(AnimationWriter.Id).ToArray();
            if (ids.Distinct().Count() != paths.Length) throw new InvalidDataException("Humanoid path hash collision.");
            var left = Fingers("Left");
            var right = Fingers("Right");
            int hips = mapped["Hips"];
            int anchor = parents[hips];
            // A transform between mapped joints still participates in the pose,
            // even though it has no muscle axes of its own.
            var included = new HashSet<int> { anchor };
            foreach (int joint in mapped.Values)
                for (int i = joint; i >= 0 && included.Add(i); i = parents[i]) { }
            var indices = included.OrderBy(i => i).ToArray();
            if (indices[0] != anchor || indices[1] != hips)
                throw new InvalidDataException("Humanoid joints must descend from Hips.");
            var reverse = Enumerable.Repeat(-1, nodes.Length).ToArray();
            for (int i = 0; i < indices.Length; i++) reverse[indices[i]] = i;
            int Index(string key) => mapped.TryGetValue(key, out int index) ? reverse[index] : -1;
            var humanParents = new int[indices.Length];
            humanParents[0] = -1;
            var pose = new F[indices.Length];
            pose[0] = Identity("data");
            var axisIds = Enumerable.Repeat(-1, indices.Length).ToArray();
            var axes = new List<F>();
            for (int i = 1; i < indices.Length; i++)
            {
                int index = indices[i], p = parents[index];
                if (p < 0 || reverse[p] < 0 || reverse[p] >= i || (i > 1 && reverse[p] == 0))
                    throw new InvalidDataException("Invalid or disconnected human chain.");
                humanParents[i] = reverse[p];
                var b = calibration.Reference[index];
                if (index == hips)
                {
                    if (!Matrix4x4.Decompose(calibration.World[index], out var scale, out _, out var position))
                        throw new InvalidDataException("Non-decomposable hips transform.");
                    pose[i] = X("data", position, calibration.Rotations[index], scale);
                }
                else pose[i] = X("data", b.Position, b.Rotation, b.Scale);
                if (!calibration.Axes.TryGetValue(index, out var joint)) continue;
                axisIds[i] = axes.Count;
                axes.Add(joint.Snapshot());
            }
            var root = X("m_RootX", calibration.Center, calibration.Rotation, Vector3.One);
            F Hand(string side, string[] keys) => Offset("m_" + side + "Hand", "Hand",
                Indices("m_HandBoneIndex", keys.Select(Index), true));
            var human = new List<F> {
                root, Skeleton("m_Skeleton", humanParents, indices.Select(i => ids[i]).ToArray(), axes.ToArray(), axisIds),
                Pose("m_SkeletonPose", pose), Hand("Left", left), Hand("Right", right),
                Indices("m_HumanBoneIndex", Body.Select(Index), true),
                List("m_HumanBoneMass", "float", calibration.Masses.Select(m => Float("data", m)), "staticvector"),
                Float("m_Scale", calibration.Center.Y)
            };
            human.AddRange(Settings(rig));
            bool hasLeft = left.Any(mapped.ContainsKey), hasRight = right.Any(mapped.ContainsKey);
            human.Add(Flag("m_HasLeftHand", hasLeft));
            human.Add(Flag("m_HasRightHand", hasRight));
            human.Add(Flag("m_HasTDoF", rig.TranslationDoF));
            var avatar = Group("m_Avatar", "AvatarConstant",
                Skeleton("m_AvatarSkeleton", parents, ids, Array.Empty<F>()),
                Pose("m_AvatarSkeletonPose", calibration.Reference.Select(b => X("data", b.Position, b.Rotation, b.Scale))),
                Pose("m_DefaultPose", calibration.Defaults.Select(b => X("data", b.Position, b.Rotation, b.Scale))),
                List("m_SkeletonNameIDArray", "uint", paths.Select(p => UInt("data", AnimationWriter.Id(p.Substring(p.LastIndexOf('/') + 1))))),
                Offset("m_Human", "Human", human.ToArray()), Indices("m_HumanSkeletonIndexArray", indices),
                Indices("m_HumanSkeletonReverseIndexArray", reverse), Int("m_RootMotionBoneIndex", -1),
                Identity("m_RootMotionBoneX"), Skeleton("m_RootMotionSkeleton", Array.Empty<int>(), Array.Empty<uint>(), Array.Empty<F>()),
                Pose("m_RootMotionSkeletonPose", Array.Empty<F>()), Indices("m_RootMotionSkeletonIndexArray", Array.Empty<int>()));
            var tos = List("m_TOS", "pair", paths.Select((p, i) =>
                Group("data", "pair", UInt("first", ids[i]), Text("second", p))), "map");
            uint capacity = AvatarSize(nodes.Length, indices.Length, axes.Count, (hasLeft ? 1 : 0) + (hasRight ? 1 : 0));
            return new ObjectSnapshot("Animator.avatar", "Avatar", new[] {
                Text("m_Name", rig.Name), UInt("m_AvatarSize", capacity), avatar, tos, Description(rig) });
        }
    }
}
