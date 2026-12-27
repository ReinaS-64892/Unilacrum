// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.IO;
using System.Linq;

namespace Unilacrum.AssetBundle
{
    // The schema supplies element types even when the particular rig contains
    // empty arrays. The same order drives both the type tree and the object.
    internal sealed partial class TypeTree
    {
        static readonly PlayerField[] Rig = RigLayout();

        static PlayerField[] RigLayout()
        {
            PlayerField Float(string name) => new("float", name, 4);
            PlayerField Int(string name) => new("int", name, 4);
            PlayerField UInt(string name) => new("unsigned int", name, 4);
            PlayerField Bool(string name, int flags = 0) => new("bool", name, 1, flags);
            PlayerField StringField(string name, int flags = 0) => new("string", name, -1, flags);
            PlayerField Tuple(string type, string name, string axes) => new(type, name, axes.Length * 4, 0x200000,
                members: axes.Select(a => new PlayerField("float", a.ToString(), 4, 0x200000)).ToArray());
            PlayerField V3(string name) => Tuple("float3", name, "xyz");
            PlayerField V4(string name) => Tuple("float4", name, "xyzw");
            PlayerField Vector3(string name) => Tuple("Vector3f", name, "xyz");
            PlayerField Vector(string name, PlayerField item, int flags = 0) => new("vector", name, -1, flags, element: item);
            PlayerField Fixed(string name, PlayerField item) => new("staticvector", name, -1, element: item);
            PlayerField Group(string type, string name, int size, params PlayerField[] members) =>
                new(type, name, size, members: members);
            PlayerField Xform(string name) => Group("xform", name, 40, V3("t"), V4("q"), V3("s"));
            PlayerField Pose(string name) => Group("OffsetPtr", name, -1,
                Group("SkeletonPose", "data", -1, Vector("m_X", Xform("data"))));
            PlayerField Skeleton(string name) => Group("OffsetPtr", name, -1,
                Group("Skeleton", "data", -1,
                    Vector("m_Node", Group("Node", "data", 8, Int("m_ParentId"), Int("m_AxesId"))),
                    Vector("m_ID", UInt("data")),
                    Vector("m_AxesArray", Group("Axes", "data", 76, V4("m_PreQ"), V4("m_PostQ"),
                        V3("m_Sgn"), Group("Limit", "m_Limit", 24, V3("m_Min"), V3("m_Max")),
                        Float("m_Length"), UInt("m_Type")))));
            PlayerField Hand(string name) => Group("OffsetPtr", name, -1,
                Group("Hand", "data", -1, Fixed("m_HandBoneIndex", Int("data"))));
            var human = new PlayerField("Human", "data", -1, Variable, 2, new[] {
                Xform("m_RootX"), Skeleton("m_Skeleton"), Pose("m_SkeletonPose"),
                Hand("m_LeftHand"), Hand("m_RightHand"), Fixed("m_HumanBoneIndex", Int("data")),
                Fixed("m_HumanBoneMass", Float("data")), Float("m_Scale"), Float("m_ArmTwist"),
                Float("m_ForeArmTwist"), Float("m_UpperLegTwist"), Float("m_LegTwist"),
                Float("m_ArmStretch"), Float("m_LegStretch"), Float("m_FeetSpacing"),
                Bool("m_HasLeftHand"), Bool("m_HasRightHand"), Bool("m_HasTDoF", Align)
            });
            var constant = new PlayerField("AvatarConstant", "m_Avatar", -1, Variable, 3, new[] {
                Skeleton("m_AvatarSkeleton"), Pose("m_AvatarSkeletonPose"), Pose("m_DefaultPose"),
                Vector("m_SkeletonNameIDArray", UInt("data")),
                new PlayerField("OffsetPtr", "m_Human", -1, Variable, members: new[] { human }),
                Vector("m_HumanSkeletonIndexArray", Int("data")), Vector("m_HumanSkeletonReverseIndexArray", Int("data")),
                Int("m_RootMotionBoneIndex"), Xform("m_RootMotionBoneX"),
                Skeleton("m_RootMotionSkeleton"), Pose("m_RootMotionSkeletonPose"),
                Vector("m_RootMotionSkeletonIndexArray", Int("data"), Align)
            });
            var limit = new PlayerField("SkeletonBoneLimit", "m_Limit", 41, Variable, members: new[] {
                Vector3("m_Min"), Vector3("m_Max"), Vector3("m_Value"), Float("m_Length"), Bool("m_Modified", Align)
            });
            var bone = new PlayerField("HumanBone", "data", -1, Variable, members: new[] {
                StringField("m_BoneName"), StringField("m_HumanName"), limit
            });
            var skeletonBone = new PlayerField("SkeletonBone", "data", -1, Variable, members: new[] {
                StringField("m_Name"), StringField("m_ParentName"), Vector3("m_Position"),
                Tuple("Quaternionf", "m_Rotation", "xyzw"), Vector3("m_Scale")
            });
            var description = new PlayerField("HumanDescription", "m_HumanDescription", -1, Variable, 3, new[] {
                Vector("m_Human", bone, Variable), Vector("m_Skeleton", skeletonBone, Variable),
                Float("m_ArmTwist"), Float("m_ForeArmTwist"), Float("m_UpperLegTwist"), Float("m_LegTwist"),
                Float("m_ArmStretch"), Float("m_LegStretch"), Float("m_FeetSpacing"), Float("m_GlobalScale"),
                StringField("m_RootMotionBoneName"), Bool("m_HasTranslationDoF"), Bool("m_HasExtraRoot"),
                Bool("m_SkeletonHasParents", Align)
            });
            var names = new PlayerField("map", "m_TOS", -1, Variable,
                element: new PlayerField("pair", "data", -1, Variable, members: new[] { UInt("first"), StringField("second") }));
            return new[] { StringField("m_Name", 0x80001), UInt("m_AvatarSize"), constant, names, description };
        }

        static void AvatarTree(TypeTree tree)
        {
            tree.Field("Avatar", "Base", -1, Variable, () =>
            {
                foreach (var field in Rig) field.Describe(tree);
            });
        }

        internal static void WriteRig(BinaryWriter writer, ObjectSnapshot rig, SceneHumanoidAvatar? humanoid)
        {
            if (rig.TypeName != "Avatar") throw new InvalidDataException("Expected an Avatar snapshot.");
            // Both rig types use the same player layout. A stale snapshot must not silently
            // replace the Humanoid bone mapping supplied by the scene.
            try
            {
                var description = rig["m_HumanDescription"];
                var bones = description["m_Human"].Children;
                if (bones.Count != (humanoid?.Human.Count ?? 0))
                    throw new InvalidDataException("Animator.avatar does not match the scene's rig.");
                if (humanoid != null)
                {
                    var skeleton = description["m_Skeleton"].Children;
                    if (!skeleton.Select(b => b["m_Name"].GetValue<string>())
                        .SequenceEqual(humanoid.Skeleton.Select(b => b.Name)))
                        throw new InvalidDataException("Animator.avatar has a different Humanoid skeleton.");
                    for (int i = 0; i < bones.Count; i++)
                        if (bones[i]["m_BoneName"].GetValue<string>() != humanoid.Human[i].BoneName ||
                            bones[i]["m_HumanName"].GetValue<string>() != humanoid.Human[i].HumanName)
                            throw new InvalidDataException("Animator.avatar has a different Humanoid bone mapping.");
                }
                foreach (var field in Rig) field.Encode(writer, rig[field.Name], owner: "Avatar");
            }
            catch (InvalidOperationException e)
            {
                throw new InvalidDataException("Missing or duplicate field in Animator.avatar.", e);
            }
        }
    }
}
