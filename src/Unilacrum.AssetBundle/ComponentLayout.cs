// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Field = Unilacrum.AssetBundle.TypeTree.PlayerField;
using static Unilacrum.AssetBundle.TypeTree;

namespace Unilacrum.AssetBundle
{
    // Closed set of native classes and SDK behaviours. Snapshot keys identify
    // instances, not scripts. All instances of one class share a type tree.
    internal sealed partial class ComponentLayout
    {
        internal readonly int ClassId;
        internal readonly ushort Version;
        internal readonly int NativeSize;
        internal readonly AvatarProfile.Script Identity;
        internal readonly Field[] Fields;
        internal bool Managed => ClassId == 114;

        ComponentLayout(string assembly, string ns, string name, Field[] fields, int classId = 114, ushort version = 1,
            bool fixedSize = false)
        {
            ClassId = classId;
            Version = version;
            Identity = new AvatarProfile.Script(assembly + ".dll", ns, name);
            Fields = fields;
            // The type tree counts field widths before byte alignment, including m_GameObject.
            NativeSize = fixedSize ? 12 + fields.Sum(f => f.Size) : -1;
        }

        static Field Float(string name) => new("float", name, 4);
        static Field Int(string name, int flags = 0) => new("int", name, 4, flags);
        static Field EnumValue(string name) => new("int", name, 4, source: "Enum");
        static Field Bool(string name, int flags = Align) => new("bool", name, 1, flags);
        static Field String(string name) => new("string", name, -1);
        static Field Link(string name, string target, int flags = 0) => new($"PPtr<{target}>", name, 12, flags);
        static Field List(string name, Field item, string source = "vector") =>
            new("vector", name, -1, Variable, element: item, source: source);
        static Field Coordinates(string name, string type, string axes) => new(type, name, axes.Length * 4, 0x200000,
            members: axes.Select(a => new Field("float", a.ToString(), 4, 0x200000)).ToArray());
        static Field V3(string name) => Coordinates(name, "Vector3f", "xyz");
        static Field Rotation(string name) => Coordinates(name, "Quaternionf", "xyzw");
        static Field Group(string name, string type, params Field[] fields) => Group(name, type, 1, fields);
        static Field Group(string name, string type, ushort version, params Field[] fields)
        {
            int size = fields.Any(f => f.Size < 0) ? -1 : fields.Sum(f => f.Size);
            int flags = size < 0 || fields.Any(f => (f.Flags & (Align | Variable)) != 0) ? Variable : 0;
            return new Field(type, name, size, flags, version, fields);
        }

        static Field Curve(string name) => Group(name, "AnimationCurve", 2,
            List("m_Curve", Group("data", "Keyframe", 3,
                Float("time"), Float("value"), Float("inSlope"), Float("outSlope"),
                Int("weightedMode"), Float("inWeight"), Float("outWeight"))),
            Int("m_PreInfinity"), Int("m_PostInfinity"), Int("m_RotationOrder")).WithFlags(0, descendants: 1);

        static readonly Dictionary<string, ComponentLayout> Layouts = Supported().ToDictionary(c => c.Identity.Name);

        static IEnumerable<ComponentLayout> Supported()
        {
            const string core = "UnityEngine.CoreModule";
            yield return new ComponentLayout(core, "UnityEngine", "Camera", Camera(), 20, 2, fixedSize: true);
            yield return new ComponentLayout(core, "UnityEngine", "Light", Light(), 108, 11, fixedSize: true);
            const int animator = 0x800000;
            yield return new ComponentLayout("UnityEngine.AnimationModule", "UnityEngine", "Animator", new[] {
                new Field("UInt8", "m_Enabled", 1, Align | 0x101, source: "bool"), Link("m_Avatar", "Avatar"),
                new Field("PPtr<RuntimeAnimatorController>", "m_Controller", 12, source: "PPtr<$RuntimeAnimatorController>"),
                Int("m_CullingMode"), Int("m_UpdateMode"), Bool("m_ApplyRootMotion", animator),
                Bool("m_LinearVelocityBlending", animator), Bool("m_StabilizeFeet", animator),
                Bool("m_AnimatePhysics", animator | Align), Bool("m_HasTransformHierarchy", animator),
                Bool("m_AllowConstantClipSamplingOptimization", animator), Bool("m_KeepAnimatorStateOnDisable", animator),
                Bool("m_WriteDefaultValuesOnDisable", animator | Align)
            }, 95, 7, fixedSize: true);
            const string physics = "UnityEngine.PhysicsModule";
            Field PhysicsMask(string name) => LayerMask(name).WithFlags(0x800000, descendants: 0x800000);
            yield return new ComponentLayout(physics, "UnityEngine", "Rigidbody", new[] {
                Float("m_Mass"), Float("m_Drag"), Float("m_AngularDrag"), V3("m_CenterOfMass"),
                V3("m_InertiaTensor"), Rotation("m_InertiaRotation"), PhysicsMask("m_IncludeLayers"),
                PhysicsMask("m_ExcludeLayers"), Bool("m_ImplicitCom", 0x800000), Bool("m_ImplicitTensor", 0x800000),
                Bool("m_UseGravity", 0), Bool("m_IsKinematic", 0),
                new Field("UInt8", "m_Interpolate", 1, Align, source: "Enum"),
                Int("m_Constraints", 0xc00001), EnumValue("m_CollisionDetection").WithFlags(0x800000)
            }, 54, 4, fixedSize: true);
            yield return new ComponentLayout(physics, "UnityEngine", "SpringJoint", new[] {
                Link("m_ConnectedBody", "Rigidbody", 1), Link("m_ConnectedArticulationBody", "ArticulationBody", 1),
                V3("m_Anchor"), Bool("m_AutoConfigureConnectedAnchor", Align | 0x800000),
                V3("m_ConnectedAnchor").WithFlags(0x800000, descendants: 0x800000),
                Float("m_Spring"), Float("m_Damper"), Float("m_MinDistance"), Float("m_MaxDistance"),
                Float("m_Tolerance"), Float("m_BreakForce"), Float("m_BreakTorque"), Bool("m_EnableCollision", 0),
                Bool("m_EnablePreprocessing"), Float("m_MassScale").WithFlags(0x800000),
                Float("m_ConnectedMassScale").WithFlags(0x800000)
            }, 145, 4, fixedSize: true);
            ComponentLayout Collider(string name, int id, ushort version, params Field[] dimensions) =>
                new ComponentLayout(physics, "UnityEngine", name, new[] {
                    Link("m_Material", "PhysicsMaterial"), PhysicsMask("m_IncludeLayers"), PhysicsMask("m_ExcludeLayers"),
                    Int("m_LayerOverridePriority", 0x800000), Bool("m_IsTrigger", 0), Bool("m_ProvidesContacts", Align | 0x800000),
                    Bool("m_Enabled", Align | 0x101)
                }.Concat(dimensions).Append(V3("m_Center")).ToArray(), id, version, fixedSize: true);
            yield return Collider("BoxCollider", 65, 3, V3("m_Size"));
            yield return Collider("SphereCollider", 135, 3, Float("m_Radius"));
            yield return Collider("CapsuleCollider", 136, 2, Float("m_Radius"), Float("m_Height"), Int("m_Direction", 0x800000));
            yield return new ComponentLayout("UnityEngine.ClothModule", "UnityEngine", "Cloth", new[] {
                Enabled(), Float("m_StretchingStiffness"), Float("m_BendingStiffness"),
                Bool("m_UseTethers", 0), Bool("m_UseGravity"), Float("m_Damping"),
                V3("m_ExternalAcceleration"), V3("m_RandomAcceleration"),
                Float("m_WorldVelocityScale"), Float("m_WorldAccelerationScale"),
                Float("m_Friction"), Float("m_CollisionMassScale"),
                Bool("m_UseContinuousCollision", 0), Bool("m_UseVirtualParticles", Align | 0x800000),
                Float("m_SolverFrequency").WithFlags(0x800000), Float("m_SleepThreshold"),
                List("m_Coefficients", Group("data", "ClothConstrainCoefficients",
                    Float("maxDistance"), Float("collisionSphereDistance"))).WithFlags(Align | 1, descendants: 1),
                List("m_CapsuleColliders", Link("data", "CapsuleCollider")),
                List("m_SphereColliders", Group("data", "ClothSphereColliderPair",
                    Link("first", "SphereCollider"), Link("second", "SphereCollider"))),
                Float("m_SelfCollisionDistance").WithFlags(0x800000),
                Float("m_SelfCollisionStiffness").WithFlags(0x800000),
                List("m_SelfAndInterCollisionIndices", new Field("unsigned int", "data", 4)),
                List("m_VirtualParticleWeights", V3("data")),
                List("m_VirtualParticleIndices", new Field("unsigned int", "data", 4))
            }, 183);
            yield return NativeConstraint("Position", 1818360608);
            yield return NativeConstraint("Rotation", 1818360609);
            yield return NativeConstraint("Scale", 1818360610);
            yield return NativeConstraint("Parent", 1773428102);
            yield return NativeConstraint("Aim", 895512359);
            yield return NativeConstraint("LookAt", 1183024399);

            yield return new ComponentLayout("UnityEngine.AudioModule", "UnityEngine", "AudioSource", AudioSource(), 82, 4);
            yield return new ComponentLayout("VRCSDK3A", "VRC.SDK3.Avatars.Components", "VRCSpatialAudioSource", SpatialAudio());
            yield return new ComponentLayout("VRCSDK3A", "VRC.SDK3.Avatars.Components", "VRCStation", new[] {
                EnumValue("PlayerMobility"), AvatarFlag("canUseStationFromStation"),
                Link("animatorController", "$RuntimeAnimatorController"), AvatarFlag("disableStationExit"), AvatarFlag("seated"),
                Link("stationEnterPlayerLocation", "$Transform"), Link("stationExitPlayerLocation", "$Transform"),
                Link("controlsObject", "$VRC_ObjectApi")
            });

            const string particles = "UnityEngine.ParticleSystemModule";
            yield return new ComponentLayout(particles, "UnityEngine", "ParticleSystem", Particles(), 198, 8);
            yield return new ComponentLayout(particles, "UnityEngine", "ParticleSystemRenderer", ParticleRenderer(), 199, 6);

            ComponentLayout Dynamics(string family, string name, Field[] fields)
            {
                string assembly = "VRC.SDK3.Dynamics." + family;
                return new ComponentLayout(assembly, assembly + ".Components", name, fields);
            }
            yield return Dynamics("PhysBone", "VRCPhysBone", PhysBone(true));
            yield return Dynamics("PhysBone", "VRCPhysBoneCollider", PhysBoneCollider());
            yield return Dynamics("Contact", "VRCContactSender", Contact(false));
            yield return Dynamics("Contact", "VRCContactReceiver", Contact(true));
            foreach (var kind in new[] { "Position", "Rotation", "Scale", "Aim", "LookAt", "Parent" })
                yield return Dynamics("Constraint", "VRC" + kind + "Constraint", VrcConstraint(kind));
            yield return new ComponentLayout("VRCSDK3A", "VRC.SDK3.Avatars.Components", "VRCHeadChop", new[] {
                ManagedList("targetBones", Group("data", "HeadChopBone", Link("transform", "$Transform"),
                    Float("scaleFactor"), EnumValue("applyCondition")), "HeadChopBone"),
                Float("globalScaleFactor")
            });
        }

        internal static ComponentLayout? Native(int classId) =>
            Layouts.Values.FirstOrDefault(layout => !layout.Managed && layout.ClassId == classId);

        internal static ComponentLayout For(ObjectSnapshot snapshot)
        {
            if (!Layouts.TryGetValue(snapshot.TypeName, out var layout) ||
                snapshot.AssemblyName != layout.Identity.Assembly || snapshot.TypeNamespace != layout.Identity.Namespace)
                throw new InvalidDataException($"Unsupported component identity for {snapshot.Key}.");
            if (snapshot.TypeName == "VRCPhysBone" && !snapshot.Fields.Any(f => f.Name == "foldout_transforms"))
                return LegacyPhysBone;
            return layout;
        }

        internal void Encode(BinaryWriter body, ObjectSnapshot snapshot, Func<SnapshotField, PlayerReference> resolve,
            bool hasScriptName = false)
        {
            try
            {
                if (snapshot.Fields.Count != Fields.Length + (Managed ? 1 : 0) + (hasScriptName ? 1 : 0))
                    throw new InvalidDataException($"Unexpected field count in {snapshot.Key} ({Identity.Name}).");
                if (Identity.Name == "VRCScaleConstraint")
                {
                    var sources = snapshot["Sources"];
                    bool hidden = float.IsNaN(snapshot["GlobalWeight"].GetValue<float>());
                    if (hidden != float.IsNaN(sources["source0"]["Weight"].GetValue<float>()) ||
                        hidden && sources["totalLength"].GetValue<long>() != 1)
                        throw new InvalidDataException("Expected a single source with matching hidden scale weights.");
                }
                foreach (var field in Fields) field.Encode(body, snapshot[field.Name], resolve, Identity.Name);
            }
            catch (Exception e) when (e is InvalidOperationException or OverflowException)
            {
                throw new InvalidDataException($"Invalid or missing field in {snapshot.Key} ({Identity.Name}).", e);
            }
        }
    }
}
