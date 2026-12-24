using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Unilacrum.AssetBundle
{
    // The schema supplies element types even when the particular rig contains
    // empty arrays. The same order drives both the type tree and the object.
    internal sealed partial class TypeTree
    {
        sealed class RigField
        {
            public readonly string Type, Name;
            public readonly int Size, Flags;
            public readonly ushort Version;
            public readonly RigField[] Members;
            public readonly RigField? Element;

            public RigField(string type, string name, int size, int flags = 0, ushort version = 1,
                RigField[]? members = null, RigField? element = null)
            {
                Type = type;
                Name = name;
                Size = size;
                Flags = flags;
                Version = version;
                Members = members ?? Array.Empty<RigField>();
                Element = element;
            }

            public void Describe(TypeTree tree)
            {
                if (Type == "string") tree.Text(Name, Flags);
                else tree.Field(Type, Name, Size, Flags, () =>
                {
                    if (Element != null)
                    {
                        // The array has its own alignment, independent of the
                        // containing vector. HumanDescription holds variable-size bones.
                        int arrayFlags = Flags & Variable;
                        if (Type == "vector" && arrayFlags != 0) arrayFlags |= Align;
                        tree.Items(0, () => Element.Describe(tree), arrayFlags);
                    }
                    foreach (var member in Members) member.Describe(tree);
                }, Version);
            }

            public void Encode(BinaryWriter writer, SnapshotField value)
            {
                string type = value.TypeName switch
                {
                    "uint" => "unsigned int",
                    "Vector3" => "Vector3f",
                    "Quaternion" => "Quaternionf",
                    _ => value.TypeName
                };
                if (value.Name != Name || Type != type || value.IsArray != (Element != null))
                    throw new InvalidDataException($"Expected {Type} {Name}, got {type} {value.Name}.");
                if (Element != null)
                {
                    writer.Write(value.Children.Count);
                    foreach (var child in value.Children) Element.Encode(writer, child);
                }
                else if (Members.Length > 0)
                {
                    if (value.Children.Count != Members.Length)
                        throw new InvalidDataException($"Unexpected {Name} member count.");
                    for (int i = 0; i < Members.Length; i++) Members[i].Encode(writer, value.Children[i]);
                }
                else switch (Type)
                {
                    case "bool": writer.Write(value.GetValue<bool>()); break;
                    case "int": writer.Write(checked((int)value.GetValue<long>())); break;
                    case "unsigned int": writer.Write(checked((uint)value.GetValue<ulong>())); break;
                    case "float":
                        float f = value.GetValue<float>();
                        if (!float.IsFinite(f)) throw new InvalidDataException($"Non-finite {Name}.");
                        writer.Write(f);
                        break;
                    case "string": PrefabBundleWriter.Text(writer, value.GetValue<string>()); break;
                    default: throw new InvalidDataException($"Unsupported rig field {Type}.");
                }
                if ((Flags & Align) != 0) PrefabBundleWriter.Align(writer, 4);
            }
        }

        static readonly RigField[] Rig = RigLayout();

        static RigField[] RigLayout()
        {
            RigField Float(string name) => new("float", name, 4);
            RigField Int(string name) => new("int", name, 4);
            RigField UInt(string name) => new("unsigned int", name, 4);
            RigField Bool(string name, int flags = 0) => new("bool", name, 1, flags);
            RigField StringField(string name, int flags = 0) => new("string", name, -1, flags);
            RigField Tuple(string type, string name, string axes) => new(type, name, axes.Length * 4, 0x200000,
                members: axes.Select(a => new RigField("float", a.ToString(), 4, 0x200000)).ToArray());
            RigField V3(string name) => Tuple("float3", name, "xyz");
            RigField V4(string name) => Tuple("float4", name, "xyzw");
            RigField Vector3(string name) => Tuple("Vector3f", name, "xyz");
            RigField Vector(string name, RigField item, int flags = 0) => new("vector", name, -1, flags, element: item);
            RigField Fixed(string name, RigField item) => new("staticvector", name, -1, element: item);
            RigField Group(string type, string name, int size, params RigField[] members) =>
                new(type, name, size, members: members);
            RigField Xform(string name) => Group("xform", name, 40, V3("t"), V4("q"), V3("s"));
            RigField Pose(string name) => Group("OffsetPtr", name, -1,
                Group("SkeletonPose", "data", -1, Vector("m_X", Xform("data"))));
            RigField Skeleton(string name) => Group("OffsetPtr", name, -1,
                Group("Skeleton", "data", -1,
                    Vector("m_Node", Group("Node", "data", 8, Int("m_ParentId"), Int("m_AxesId"))),
                    Vector("m_ID", UInt("data")),
                    Vector("m_AxesArray", Group("Axes", "data", 76, V4("m_PreQ"), V4("m_PostQ"),
                        V3("m_Sgn"), Group("Limit", "m_Limit", 24, V3("m_Min"), V3("m_Max")),
                        Float("m_Length"), UInt("m_Type")))));
            RigField Hand(string name) => Group("OffsetPtr", name, -1,
                Group("Hand", "data", -1, Fixed("m_HandBoneIndex", Int("data"))));
            var human = new RigField("Human", "data", -1, Variable, 2, new[] {
                Xform("m_RootX"), Skeleton("m_Skeleton"), Pose("m_SkeletonPose"),
                Hand("m_LeftHand"), Hand("m_RightHand"), Fixed("m_HumanBoneIndex", Int("data")),
                Fixed("m_HumanBoneMass", Float("data")), Float("m_Scale"), Float("m_ArmTwist"),
                Float("m_ForeArmTwist"), Float("m_UpperLegTwist"), Float("m_LegTwist"),
                Float("m_ArmStretch"), Float("m_LegStretch"), Float("m_FeetSpacing"),
                Bool("m_HasLeftHand"), Bool("m_HasRightHand"), Bool("m_HasTDoF", Align)
            });
            var constant = new RigField("AvatarConstant", "m_Avatar", -1, Variable, 3, new[] {
                Skeleton("m_AvatarSkeleton"), Pose("m_AvatarSkeletonPose"), Pose("m_DefaultPose"),
                Vector("m_SkeletonNameIDArray", UInt("data")),
                new RigField("OffsetPtr", "m_Human", -1, Variable, members: new[] { human }),
                Vector("m_HumanSkeletonIndexArray", Int("data")), Vector("m_HumanSkeletonReverseIndexArray", Int("data")),
                Int("m_RootMotionBoneIndex"), Xform("m_RootMotionBoneX"),
                Skeleton("m_RootMotionSkeleton"), Pose("m_RootMotionSkeletonPose"),
                Vector("m_RootMotionSkeletonIndexArray", Int("data"), Align)
            });
            var limit = new RigField("SkeletonBoneLimit", "m_Limit", 41, Variable, members: new[] {
                Vector3("m_Min"), Vector3("m_Max"), Vector3("m_Value"), Float("m_Length"), Bool("m_Modified", Align)
            });
            var bone = new RigField("HumanBone", "data", -1, Variable, members: new[] {
                StringField("m_BoneName"), StringField("m_HumanName"), limit
            });
            var skeletonBone = new RigField("SkeletonBone", "data", -1, Variable, members: new[] {
                StringField("m_Name"), StringField("m_ParentName"), Vector3("m_Position"),
                Tuple("Quaternionf", "m_Rotation", "xyzw"), Vector3("m_Scale")
            });
            var description = new RigField("HumanDescription", "m_HumanDescription", -1, Variable, 3, new[] {
                Vector("m_Human", bone, Variable), Vector("m_Skeleton", skeletonBone, Variable),
                Float("m_ArmTwist"), Float("m_ForeArmTwist"), Float("m_UpperLegTwist"), Float("m_LegTwist"),
                Float("m_ArmStretch"), Float("m_LegStretch"), Float("m_FeetSpacing"), Float("m_GlobalScale"),
                StringField("m_RootMotionBoneName"), Bool("m_HasTranslationDoF"), Bool("m_HasExtraRoot"),
                Bool("m_SkeletonHasParents", Align)
            });
            var names = new RigField("map", "m_TOS", -1, Variable,
                element: new RigField("pair", "data", -1, Variable, members: new[] { UInt("first"), StringField("second") }));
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
                foreach (var field in Rig) field.Encode(writer, rig[field.Name]);
            }
            catch (InvalidOperationException e)
            {
                throw new InvalidDataException("Missing or duplicate field in Animator.avatar.", e);
            }
        }
    }
}
