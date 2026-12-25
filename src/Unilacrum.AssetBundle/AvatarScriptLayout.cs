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
            yield return Bool("launchedFromSDKPipeline");
            yield return Bool("completedSDKPipeline");
            yield return String("blueprintId");
            yield return EnumValue("contentType");
            yield return String("assetBundleUnityVersion");
            yield return EnumValue("fallbackStatus");
        }

        internal static IEnumerable<Field> DescriptorFields()
        {
            yield return String("Name");
            yield return V3("ViewPosition");
            yield return EnumValue("Animations");
            yield return Bool("ScaleIPD");
            yield return EnumValue("lipSync");
            yield return Link("lipSyncJawBone", "$Transform");
            yield return Rotation("lipSyncJawClosed");
            yield return Rotation("lipSyncJawOpen");
            yield return Link("VisemeSkinnedMesh", "$SkinnedMeshRenderer");
            yield return String("MouthOpenBlendShapeName");
            yield return List("VisemeBlendShapes", String("data"));
            yield return String("unityVersion");
            yield return String("sdkVersion");
            yield return V3("portraitCameraPositionOffset");
            yield return Rotation("portraitCameraRotationOffset");
            yield return NetworkIds;
            yield return Bool("customExpressions");
            yield return Link("expressionsMenu", "$VRCExpressionsMenu");
            yield return Link("expressionParameters", "$VRCExpressionParameters");
            yield return Bool("enableEyeLook");
            yield return EyeLook();
            yield return Bool("customizeAnimationLayers");
            Field LayerFlag(string name) => new("UInt8", name, 1, TypeTree.Align | 0x100, source: "bool");
            var layer = Group("data", "CustomAnimLayer", LayerFlag("isEnabled"), EnumValue("type"),
                Link("animatorController", "$RuntimeAnimatorController"), Link("mask", "$AvatarMask"), LayerFlag("isDefault"));
            yield return List("baseAnimationLayers", layer, layer.Type);
            yield return List("specialAnimationLayers", layer, layer.Type);
            yield return Link("AnimationPreset", "$ScriptableObject");
            yield return List("animationHashSet", Group("data", "DebugHash", Int("hash"), String("name")), "DebugHash");
            yield return Bool("autoFootsteps");
            yield return Bool("autoLocomotion");
            foreach (var collider in DescriptorColliders()) yield return collider;
            yield return Bool("enableFaceTracking");
            yield return Bool("useAllTrackingKeys");
            yield return List("faceTrackingMeshes", Link("data", "$SkinnedMeshRenderer"));
            yield return List("faceTrackingBlendshapesSetList", Group("data", "FaceTrackingBlendshapesSet",
                String("setName"), Float("setWeight"), List("faceTrackingBlendshapeNames", String("data")),
                List("faceTrackingBlendshapeMultipliers", Float("data")), List("visemeBlendshapeNames", String("data")),
                List("visemeBlendshapeMultipliers", Float("data"))), "FaceTrackingBlendshapesSet");
            yield return List("faceTrackingParameterBehaviors", Group("data", "FaceTrackingParameterBehavior",
                EnumValue("targetMode"), String("outputParameterName"), String("targetBlendSetName"),
                String("targetBlendshapeName"), String("weightBlendSetName"), List("inputTrackingKeys", Int("data")),
                List("inputTrackingKeyNames", String("data")), List("inputInverted", Bool("data", 0)),
                EnumValue("combineMode"), String("customExpression")), "FaceTrackingParameterBehavior");
            yield return EnumValue("visemeDampenMode");
            yield return Float("visemeDampenAmount");
        }

        static Field EyeLook()
        {
            Field Eyes(string name) => Group(name, "EyeRotations", Bool("linked"), Rotation("left"), Rotation("right"));
            Field Lids(string name) => Group(name, "EyelidRotations", Eyes("upper"), Eyes("lower"));
            return Group("customEyeLookSettings", "CustomEyeLookSettings",
                Group("eyeMovement", "EyeMovements", Float("confidence"), Float("excitement")),
                EnumValue("eyeGazeMode"), Link("leftEye", "$Transform"), Link("rightEye", "$Transform"),
                Eyes("eyesLookingStraight"), Eyes("eyesLookingUp"), Eyes("eyesLookingDown"),
                Eyes("eyesLookingLeft"), Eyes("eyesLookingRight"), EnumValue("eyelidType"),
                Link("upperLeftEyelid", "$Transform"), Link("upperRightEyelid", "$Transform"),
                Link("lowerLeftEyelid", "$Transform"), Link("lowerRightEyelid", "$Transform"),
                Lids("eyelidsDefault"), Lids("eyelidsClosed"), Lids("eyelidsLookingUp"), Lids("eyelidsLookingDown"),
                Link("eyelidsSkinnedMesh", "$SkinnedMeshRenderer"), List("eyelidsBlendshapes", Int("data")));
        }
    }
}
