// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.IO;
using System.Linq;
using Field = Unilacrum.AssetBundle.TypeTree.PlayerField;

namespace Unilacrum.AssetBundle
{
    internal sealed partial class ComponentLayout
    {
        // Scriptable assets live outside the GameObject component lists.
        static readonly ComponentLayout[] PlaybackScripts = ScriptableAssets();

        static ComponentLayout[] ScriptableAssets()
        {
            ComponentLayout Behaviour(string name, params Field[] fields) =>
                new("VRCSDK3A", "VRC.SDK3.Avatars.Components", name, fields);
            ComponentLayout Expression(string name, params Field[] fields) =>
                new("VRCSDK3A", "VRC.SDK3.Avatars.ScriptableObjects", name, fields);
            Field Parameter(string name) => Group(name, "Parameter", String("name"));
            return new[] {
                Behaviour("VRCAnimatorPlayAudio", Link("Source", "$AudioSource", 1), String("SourcePath"),
                    EnumValue("PlaybackOrder"), String("ParameterName"), V2("Volume"), EnumValue("VolumeApplySettings"),
                    V2("Pitch"), EnumValue("PitchApplySettings"), ManagedList("Clips", Link("data", "$AudioClip")),
                    EnumValue("ClipsApplySettings"), AvatarFlag("Loop"), EnumValue("LoopApplySettings"),
                    Float("DelayInSeconds"), AvatarFlag("PlayOnEnter"), AvatarFlag("StopOnEnter"),
                    AvatarFlag("PlayOnExit"), AvatarFlag("StopOnExit"), Int("playbackIndex").WithFlags(1)),
                Behaviour("VRCAnimatorTrackingControl",
                    EnumValue("trackingHead"), EnumValue("trackingLeftHand"), EnumValue("trackingRightHand"),
                    EnumValue("trackingHip"), EnumValue("trackingLeftFoot"), EnumValue("trackingRightFoot"),
                    EnumValue("trackingLeftFingers"), EnumValue("trackingRightFingers"), EnumValue("trackingEyes"),
                    EnumValue("trackingMouth"), String("debugString")),
                Behaviour("VRCAnimatorLayerControl", EnumValue("playable"), Int("layer"),
                    Float("goalWeight"), Float("blendDuration"), String("debugString")),
                Behaviour("VRCPlayableLayerControl", EnumValue("layer"), Float("goalWeight"), Float("blendDuration"),
                    String("debugString"), Int("outputParamHash").WithFlags(1)),
                Behaviour("VRCAnimatorLocomotionControl", AvatarFlag("disableLocomotion"), String("debugString")),
                Behaviour("VRCAnimatorTemporaryPoseSpace", AvatarFlag("enterPoseSpace"), AvatarFlag("fixedDelay"),
                    Float("delayTime"), String("debugString")),
                Behaviour("VRCAvatarParameterDriver", ManagedList("parameters", Group("data", "Parameter",
                    EnumValue("type"), String("name"), String("source"), Float("value"), Float("valueMin"),
                    Float("valueMax"), Float("chance"), AvatarFlag("preventRepeats"), AvatarFlag("convertRange"),
                    Float("sourceMin"), Float("sourceMax"), Float("destMin"), Float("destMax")), "Parameter"),
                    AvatarFlag("localOnly"), String("debugString")),
                Expression("VRCExpressionParameters", AvatarFlag("isEmpty"), ManagedList("parameters", Group("data", "Parameter",
                    String("name"), EnumValue("valueType"), AvatarFlag("saved"), Float("defaultValue"), AvatarFlag("networkSynced"),
                    Byte("bitWidth", TypeTree.Align), AvatarFlag("useCustomLerpDuration"), Float("customLerpDuration"),
                    AvatarFlag("flippedRepresentation")), "Parameter")),
                Expression("VRCExpressionsMenu", Link("Parameters", "$VRCExpressionParameters"),
                    ManagedList("controls", Group("data", "Control", String("name"), Link("icon", "$Texture2D"),
                        EnumValue("type"), Parameter("parameter"), Float("value"), EnumValue("style"),
                        Link("subMenu", "$VRCExpressionsMenu"), ManagedList("subParameters", Parameter("data"), "Parameter"),
                        ManagedList("labels", Group("data", "Label", String("name"), Link("icon", "$Texture2D")), "Label")), "Control"))
            };
        }

        internal static ComponentLayout PlaybackScript(ObjectSnapshot data)
        {
            var script = PlaybackScripts.SingleOrDefault(l => l.Identity.Name == data.TypeName);
            bool behaviour = data.Key.StartsWith("AvatarBehaviour.", StringComparison.Ordinal);
            if (script == null || script.Identity.Assembly != data.AssemblyName ||
                script.Identity.Namespace != data.TypeNamespace ||
                behaviour != (data.TypeNamespace == "VRC.SDK3.Avatars.Components"))
                throw new InvalidDataException($"Unsupported playback script on {data.Key}.");
            return script;
        }
    }
}
