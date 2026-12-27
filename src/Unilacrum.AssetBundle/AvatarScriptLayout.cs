// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Generic;
using Field = Unilacrum.AssetBundle.TypeTree.PlayerField;

namespace Unilacrum.AssetBundle
{
    // Player declarations are independent of the current values, in particular
    // null references and empty lists. The same fields drive both encoders.
    internal sealed partial class ComponentLayout
    {
        internal static IEnumerable<Field> PipelineFields()
        {
            const int hidden = 1;
            yield return AvatarFlag("launchedFromSDKPipeline").WithFlags(hidden);
            yield return AvatarFlag("completedSDKPipeline").WithFlags(hidden);
            yield return String("blueprintId").WithFlags(hidden);
            yield return EnumValue("contentType").WithFlags(hidden);
            yield return String("assetBundleUnityVersion").WithFlags(hidden);
            yield return EnumValue("fallbackStatus").WithFlags(hidden);
        }

        static Field AvatarFlag(string name, int alignment = TypeTree.Align) =>
            new("UInt8", name, 1, alignment | 0x100, source: "bool");

        // Managed lists of records use the record name as their container type.
        // References and records without aligned members need no array padding.
        static Field ManagedList(string name, Field item, string type = "vector")
        {
            int flags = type == "vector"
                ? item.Type.StartsWith("PPtr<", System.StringComparison.Ordinal) ? 0 : TypeTree.Variable
                : item.Flags & TypeTree.Variable;
            return new Field(type, name, -1, flags, element: item,
                arrayFlags: item.Type == "string" ? TypeTree.Align | TypeTree.Variable : null);
        }

        internal static IEnumerable<Field> DescriptorFields()
        {
            yield return String("Name");
            yield return V3("ViewPosition");
            yield return EnumValue("Animations");
            yield return AvatarFlag("ScaleIPD");
            yield return EnumValue("lipSync");
            yield return Link("lipSyncJawBone", "$Transform");
            yield return Rotation("lipSyncJawClosed");
            yield return Rotation("lipSyncJawOpen");
            yield return Link("VisemeSkinnedMesh", "$SkinnedMeshRenderer");
            yield return String("MouthOpenBlendShapeName");
            yield return ManagedList("VisemeBlendShapes", String("data"));
            yield return String("unityVersion");
            yield return String("sdkVersion");
            yield return V3("portraitCameraPositionOffset");
            yield return Rotation("portraitCameraRotationOffset");
            yield return NetworkIds;
            yield return AvatarFlag("customExpressions");
            yield return Link("expressionsMenu", "$VRCExpressionsMenu");
            yield return Link("expressionParameters", "$VRCExpressionParameters");
            yield return AvatarFlag("enableEyeLook");
            yield return EyeLook();
            yield return AvatarFlag("customizeAnimationLayers");
            var layer = Group("data", "CustomAnimLayer", AvatarFlag("isEnabled"), EnumValue("type"),
                Link("animatorController", "$RuntimeAnimatorController"), Link("mask", "$AvatarMask"), AvatarFlag("isDefault"));
            yield return ManagedList("baseAnimationLayers", layer, layer.Type);
            yield return ManagedList("specialAnimationLayers", layer, layer.Type);
            yield return Link("AnimationPreset", "$ScriptableObject");
            yield return ManagedList("animationHashSet", Group("data", "DebugHash", Int("hash"), String("name")), "DebugHash").WithFlags(1, 1);
            yield return AvatarFlag("autoFootsteps");
            yield return AvatarFlag("autoLocomotion");
            foreach (var collider in DescriptorColliders()) yield return collider;
            yield return AvatarFlag("enableFaceTracking");
            yield return AvatarFlag("useAllTrackingKeys");
            yield return ManagedList("faceTrackingMeshes", Link("data", "$SkinnedMeshRenderer"));
            yield return ManagedList("faceTrackingBlendshapesSetList", Group("data", "FaceTrackingBlendshapesSet",
                String("setName"), Float("setWeight"), ManagedList("faceTrackingBlendshapeNames", String("data")),
                ManagedList("faceTrackingBlendshapeMultipliers", Float("data")), ManagedList("visemeBlendshapeNames", String("data")),
                ManagedList("visemeBlendshapeMultipliers", Float("data"))), "FaceTrackingBlendshapesSet");
            yield return ManagedList("faceTrackingParameterBehaviors", Group("data", "FaceTrackingParameterBehavior",
                EnumValue("targetMode"), String("outputParameterName"), String("targetBlendSetName"),
                String("targetBlendshapeName"), String("weightBlendSetName"), ManagedList("inputTrackingKeys", Int("data")),
                ManagedList("inputTrackingKeyNames", String("data")), ManagedList("inputInverted", AvatarFlag("data", 0)).WithFlags(0x4100, 0x100),
                EnumValue("combineMode"), String("customExpression")), "FaceTrackingParameterBehavior");
            yield return EnumValue("visemeDampenMode");
            yield return Float("visemeDampenAmount");
        }

        static Field EyeLook()
        {
            Field Eyes(string name) => Group(name, "EyeRotations", AvatarFlag("linked"), Rotation("left"), Rotation("right"));
            Field Lids(string name) => Group(name, "EyelidRotations", Eyes("upper"), Eyes("lower"));
            return Group("customEyeLookSettings", "CustomEyeLookSettings",
                Group("eyeMovement", "EyeMovements", Float("confidence"), Float("excitement")),
                EnumValue("eyeGazeMode"), Link("leftEye", "$Transform"), Link("rightEye", "$Transform"),
                Eyes("eyesLookingStraight"), Eyes("eyesLookingUp"), Eyes("eyesLookingDown"),
                Eyes("eyesLookingLeft"), Eyes("eyesLookingRight"), EnumValue("eyelidType"),
                Link("upperLeftEyelid", "$Transform"), Link("upperRightEyelid", "$Transform"),
                Link("lowerLeftEyelid", "$Transform"), Link("lowerRightEyelid", "$Transform"),
                Lids("eyelidsDefault"), Lids("eyelidsClosed"), Lids("eyelidsLookingUp"), Lids("eyelidsLookingDown"),
                Link("eyelidsSkinnedMesh", "$SkinnedMeshRenderer"), ManagedList("eyelidsBlendshapes", Int("data")));
        }
    }
}
