using System.Collections.Generic;
using Field = Unilacrum.AssetBundle.TypeTree.PlayerField;

namespace Unilacrum.AssetBundle
{
    internal sealed partial class ComponentLayout
    {
        internal static readonly Field NetworkIds = DescriptorList("networkIDs", Group("data", "NetworkIDPair",
            Link("gameObject", "$GameObject"), Int("ID"), DescriptorList("SerializedTypeNames", String("data"))), "NetworkIDPair");

        internal static IEnumerable<Field> DescriptorColliders()
        {
            foreach (var part in new[] {
                "head", "torso", "footR", "footL", "handR", "handL",
                "fingerIndexL", "fingerMiddleL", "fingerRingL", "fingerLittleL",
                "fingerIndexR", "fingerMiddleR", "fingerRingR", "fingerLittleR" })
                yield return Group("collider_" + part, "ColliderConfig", DescriptorFlag("isMirrored"),
                    EnumValue("state"), Link("transform", "$Transform"), Float("radius"), Float("height"),
                    V3("position"), Rotation("rotation"));
        }

        // Older captures explicitly removed these UI properties even though the
        // SDK serializes them with the component. Keep their original layout.
        static readonly ComponentLayout LegacyPhysBone = new("VRC.SDK3.Dynamics.PhysBone",
            "VRC.SDK3.Dynamics.PhysBone.Components", "VRCPhysBone", PhysBone(false));

        static Field[] PhysBone(bool display)
        {
            Field Permission(string name) => Group(name, "PermissionFilter",
                Bool("allowSelf"), Bool("allowOthers"), EnumValue("contentTypes"));
            var fields = new List<Field>();
            if (display)
                foreach (var name in new[] { "transforms", "forces", "collision", "stretchsquish", "limits", "grabpose", "options", "gizmos" })
                    fields.Add(Bool("foldout_" + name));
            fields.AddRange(new[] {
                EnumValue("version"), EnumValue("integrationType"), Link("rootTransform", "$Transform"),
                List("ignoreTransforms", Link("data", "$Transform")), Bool("ignoreOtherPhysBones"),
                V3("endpointPosition"), EnumValue("multiChildType"),
                Float("pull"), Curve("pullCurve"), Float("spring"), Curve("springCurve"),
                Float("stiffness"), Curve("stiffnessCurve"), Float("gravity"), Curve("gravityCurve"),
                Float("gravityFalloff"), Curve("gravityFalloffCurve"),
                EnumValue("immobileType"), Float("immobile"), Curve("immobileCurve"),
                EnumValue("allowCollision"), Permission("collisionFilter"), Float("radius"), Curve("radiusCurve"),
                List("colliders", Link("data", "$VRCPhysBoneColliderBase")), EnumValue("limitType"),
                Float("maxAngleX"), Curve("maxAngleXCurve"), Float("maxAngleZ"), Curve("maxAngleZCurve"),
                V3("limitRotation"), Curve("limitRotationXCurve"), Curve("limitRotationYCurve"), Curve("limitRotationZCurve"),
                EnumValue("allowGrabbing"), Permission("grabFilter"), EnumValue("allowPosing"), Permission("poseFilter"),
                Bool("snapToHand"), Float("grabMovement"), Float("maxStretch"), Curve("maxStretchCurve"),
                Float("maxSquish"), Curve("maxSquishCurve"), Float("stretchMotion"), Curve("stretchMotionCurve"),
                Bool("isAnimated"), Bool("resetWhenDisabled"), String("parameter")
            });
            if (display)
                fields.AddRange(new[] { Bool("showGizmos"), Float("boneOpacity"), Float("limitOpacity") });
            return fields.ToArray();
        }

        static Field[] PhysBoneCollider() => new[] {
            Link("rootTransform", "$Transform"), EnumValue("shapeType"), Bool("insideBounds"),
            Float("radius"), Float("height"), V3("position"), Rotation("rotation"), Bool("bonesAsSpheres"),
            EnumValue("globalCollision"), Bool("globalCollisionAllowSelf"), Bool("globalCollisionAllowOthers"),
            EnumValue("globalCollisionFlags"), Int("_globalCollisionSerializationVersion"),
            List("globalIgnoredPhysBones", Link("data", "$VRCPhysBoneBase"))
        };

        static Field[] Contact(bool receiver)
        {
            var fields = new List<Field> {
                Link("rootTransform", "$Transform"), EnumValue("shapeType"), Float("radius"), Float("height"),
                V3("size"), V3("position"), Rotation("rotation"), Bool("localOnly"), EnumValue("contentTypes"),
                List("collisionTags", String("data"))
            };
            if (receiver) fields.AddRange(new[] {
                Bool("allowSelf"), Bool("allowOthers"), Bool("useFaceProximity"), EnumValue("receiverType"),
                String("parameter"), Float("minVelocity"), Bool("writeToMaterials"), Bool("writeToMaterialsContactTags"),
                String("separateShaderParameter"), List("shaderTargetRenderers", Link("data", "$Renderer")),
                EnumValue("advancedParameters")
            });
            return fields.ToArray();
        }

        static Field[] VrcConstraint(string kind)
        {
            Field Source(string name) => Group(name, "VRCConstraintSource",
                Link("SourceTransform", "$Transform"), Float("Weight"),
                V3("ParentPositionOffset"), V3("ParentRotationOffset"));
            // The first 16 entries have separate animatable property paths.
            var sources = new List<Field>();
            for (int i = 0; i < 16; i++) sources.Add(Source("source" + i));
            sources.Add(Int("totalLength"));
            sources.Add(List("overflowList", Source("data"), "VRCConstraintSource"));
            var fields = new List<Field> {
                Bool("IsActive"), Float("GlobalWeight"), Link("TargetTransform", "$Transform"), Float("SmoothingFactor"),
                Bool("SolveInLocalSpace"), Bool("FreezeToWorld"), Bool("RebakeOffsetsWhenUnfrozen"), Bool("Locked"),
                Group("Sources", "VRCConstraintSourceKeyableList", sources.ToArray()),
                Int("cachedExecutionGroupIndex"), Int("latestValidExecutionGroupIndex")
            };
            void Axes(string property)
            {
                fields.Add(V3(property + "AtRest"));
                if (kind != "Parent") fields.Add(V3(property + "Offset"));
                if (kind is "Aim" or "LookAt") fields.Add(Link("WorldUpTransform", "$Transform"));
                if (kind != "LookAt")
                    foreach (char axis in "XYZ") fields.Add(Bool("Affects" + property + axis));
            }
            if (kind is "Parent" or "Position") Axes("Position");
            if (kind is "Parent" or "Rotation" or "Aim" or "LookAt") Axes("Rotation");
            if (kind == "Scale") Axes("Scale");
            if (kind == "LookAt") fields.AddRange(new[] { Float("Roll"), Bool("UseUpTransform") });
            if (kind == "Aim") fields.AddRange(new[] {
                V3("AimAxis"), V3("UpAxis"), EnumValue("WorldUp"), V3("WorldUpVector")
            });
            return fields.ToArray();
        }
    }
}
