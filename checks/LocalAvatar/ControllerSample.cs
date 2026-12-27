// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using Menu = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu;
using Parameters = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionParameters;

// Compare a generated controller against the source asset with identical
// public Animator inputs. No source controller is needed by the writer.
public static class ControllerSample
{
    const string Path = "Assets/SampleBase.controller";
    const string Axis = "Left Arm Down-Up";
    public static void Create(VRCAvatarDescriptor descriptor)
    {
        var marker = new GameObject("Marker");
        marker.transform.SetParent(descriptor.transform, false);
        var ctrl = AnimatorController.CreateAnimatorControllerAtPath(Path);
        ctrl.AddParameter("X", AnimatorControllerParameterType.Float);
        ctrl.AddParameter("Y", AnimatorControllerParameterType.Float);
        ctrl.AddParameter("Mode", AnimatorControllerParameterType.Int);
        ctrl.AddParameter("Done", AnimatorControllerParameterType.Trigger);
        var machine = ctrl.layers[0].stateMachine;
        var walk = machine.AddState("Walk");
        machine.defaultState = walk;
        var nested = machine.AddStateMachine("Inner");
        var pose = nested.AddState("Pose");
        nested.defaultState = pose;
        var enter = walk.AddTransition(nested);
        enter.AddCondition(AnimatorConditionMode.Equals, 1, "Mode");
        enter.duration = 0;
        var leave = pose.AddExitTransition();
        leave.AddCondition(AnimatorConditionMode.If, 0, "Done");
        leave.duration = 0;
        machine.AddStateMachineTransition(nested, walk);
        var tracking = pose.AddStateMachineBehaviour<VRCAnimatorTrackingControl>();
        tracking.debugString = "Sample tracking";
        var locomotion = pose.AddStateMachineBehaviour<VRCAnimatorLocomotionControl>();
        locomotion.disableLocomotion = true;
        locomotion.debugString = "Sample locomotion";
        var layer = walk.AddStateMachineBehaviour<VRCAnimatorLayerControl>();
        layer.layer = 1;
        layer.blendDuration = .5f;
        layer.goalWeight = .625f;

        AnimationClip Sample(int i, Vector2 position)
        {
            var clip = new AnimationClip { frameRate = 30, name = "Stride" + i };
            void Add(string path, System.Type type, string name, AnimationCurve curve) =>
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, type, name), curve);
            Add("", typeof(Animator), Axis, AnimationCurve.Linear(0, .1f * i, 1, -.1f * i));
            if (i == 4)
            {
                // Exercise both normalization and relative translation.
                Add("", typeof(Animator), "RootT.x", AnimationCurve.Linear(0, .2f, 1, .9f));
                Add("", typeof(Animator), "RootQ.x", AnimationCurve.Linear(0, .25f, 1, .0625f));
                Add("", typeof(Animator), "RootQ.y", AnimationCurve.Linear(0, .33f, 1, .42f));
                Add("", typeof(Animator), "RootQ.z", AnimationCurve.Linear(0, .48f, 1, .07f));
                Add("", typeof(Animator), "RootQ.w", AnimationCurve.Linear(0, .61f, 1, .59f));
            }
            if (i == 5)
            {
                Add("", typeof(Animator), HumanTrait.MuscleName[0], new AnimationCurve(
                    new Keyframe(0, 0), new Keyframe(1, 1e-6f)));
                Add("", typeof(Animator), HumanTrait.MuscleName[1], new AnimationCurve(
                    new Keyframe(0, 0, 0, float.PositiveInfinity), new Keyframe(1, 0, float.PositiveInfinity, 0)));
                Add("", typeof(Animator), HumanTrait.MuscleName[2], new AnimationCurve(
                    new Keyframe(.115f, 0) { outWeight = .4f, weightedMode = WeightedMode.Out },
                    new Keyframe(.847f, .125f) { inWeight = .2f, weightedMode = WeightedMode.In }));
            }
            if (i == 6)
            {
                Add("", typeof(Animator), "SpineTDOF.y", AnimationCurve.Linear(0, 0, 1, .25f));
                Add("", typeof(Animator), "RootT.x", AnimationCurve.EaseInOut(.2f, 0, .4f, .125f));
            }
            if (i == 7)
            {
                Add("", typeof(Animator), "RootT.y", AnimationCurve.Linear(0, .5f, 1, .75f));
                Add("", typeof(Animator), "LeftFootT.z", AnimationCurve.Linear(0, .25f, 1, -.25f));
                Add("", typeof(Animator), "LeftHand.Thumb.1 Stretched", AnimationCurve.Linear(0, .25f, 1, .5f));
            }
            Add("Marker", typeof(Transform), "m_LocalPosition.x", AnimationCurve.Linear(0, position.x, 1, position.x + .5f));
            var vertical = AnimationCurve.Constant(0, 1, position.y);
            if (i == 3) vertical.AddKey(.25f, position.y);
            Add("Marker", typeof(Transform), "m_LocalPosition.y", vertical);
            Add("Marker", typeof(Transform), "m_LocalPosition.z", AnimationCurve.EaseInOut(0, 0, 1, .5f));
            if (i == 6)
            {
                var range = AnimationUtility.GetAnimationClipSettings(clip);
                range.startTime = .25f;
                range.stopTime = .75f;
                AnimationUtility.SetAnimationClipSettings(clip, range);
                // The root is dense, while the translation and transform
                // stay streamed. The clip starts between frames 7 and 8.
                using var serialized = new SerializedObject(clip);
                using var quality = serialized.FindProperty("m_UseHighQualityCurve");
                quality.boolValue = false;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            AssetDatabase.CreateAsset(clip, "Assets/" + clip.name + ".anim");
            return clip;
        }
        var points = new[] { Vector2.zero, Vector2.right, Vector2.up, Vector2.left, Vector2.down,
            Vector2.one, new Vector2(2, 0), Vector2.zero };
        var clips = points.Select((p, i) => Sample(i, p)).ToArray();
        var seat = AnimatorController.CreateAnimatorControllerAtPath("Assets/Seat.controller");
        seat.AddMotion(clips[0]);
        for (int i = 0; i < 2; i++)
        {
            var station = new GameObject("Seat" + i).AddComponent<VRCStation>();
            station.transform.SetParent(marker.transform, false);
            station.stationEnterPlayerLocation = new GameObject("Enter").transform;
            station.stationExitPlayerLocation = new GameObject("Exit").transform;
            station.stationEnterPlayerLocation.SetParent(station.transform, false);
            station.stationExitPlayerLocation.SetParent(station.transform, false);
            station.stationEnterPlayerLocation.localPosition = Vector3.up * .5f;
            station.stationExitPlayerLocation.localPosition = Vector3.forward * .75f;
            station.seated = true;
            station.canUseStationFromStation = i == 1;
            station.animatorController = seat;
            station.gameObject.SetActive(false);
        }
        var settings = AnimationUtility.GetAnimationClipSettings(clips[1]);
        settings.hasAdditiveReferencePose = true;
        settings.additiveReferencePoseClip = clips[2];
        settings.additiveReferencePoseTime = .25f;
        AnimationUtility.SetAnimationClipSettings(clips[1], settings);
        BlendTree Tree(BlendTreeType type, int count)
        {
            var tree = new BlendTree { name = type.ToString(), blendParameter = "X", blendParameterY = "Y",
                blendType = type, useAutomaticThresholds = false };
            AssetDatabase.AddObjectToAsset(tree, ctrl);
            tree.children = points.Take(count).Select((p, i) => new ChildMotion { motion = clips[i],
                timeScale = 1, threshold = i, position = p, directBlendParameter = i == 0 ? "X" : "Y" }).ToArray();
            return tree;
        }
        walk.motion = Tree(BlendTreeType.FreeformDirectional2D, points.Length);
        pose.motion = Tree(BlendTreeType.Simple1D, 2);
        var mix = machine.AddState("Mix");
        mix.motion = Tree(BlendTreeType.Direct, 2);
        var jump = machine.AddAnyStateTransition(mix);
        jump.AddCondition(AnimatorConditionMode.Equals, 2, "Mode");
        jump.duration = 0;
        jump.canTransitionToSelf = false;

        var mask = new AvatarMask { name = "Partial", transformCount = 2 };
        mask.SetHumanoidBodyPartActive(AvatarMaskBodyPart.RightArm, false);
        mask.SetTransformPath(0, "");
        mask.SetTransformActive(0, true);
        mask.SetTransformPath(1, "Marker");
        mask.SetTransformActive(1, false);
        AssetDatabase.CreateAsset(mask, "Assets/Partial.mask");
        ctrl.AddLayer("Empty");
        var layers = ctrl.layers;
        var controllerMask = Object.Instantiate(mask);
        controllerMask.name = "ControllerOnly";
        AssetDatabase.CreateAsset(controllerMask, "Assets/ControllerOnly.mask");
        layers[1].avatarMask = controllerMask;
        ctrl.layers = layers;
        descriptor.baseAnimationLayers[0].isDefault = false;
        descriptor.baseAnimationLayers[0].animatorController = ctrl;
        descriptor.baseAnimationLayers[0].mask = mask;
        var parameters = ScriptableObject.CreateInstance<Parameters>();
        parameters.parameters = new[] { new Parameters.Parameter { name = "Show", valueType = Parameters.ValueType.Bool,
            defaultValue = 0, saved = true, networkSynced = true } };
        AssetDatabase.CreateAsset(parameters, "Assets/Parameters.asset");
        var menu = ScriptableObject.CreateInstance<Menu>();
        var sub = ScriptableObject.CreateInstance<Menu>();
        sub.controls.Add(new Menu.Control { name = "Toggle", type = Menu.Control.ControlType.Toggle,
            parameter = new Menu.Control.Parameter { name = "Show" }, value = 1 });
        AssetDatabase.CreateAsset(sub, "Assets/Toggle.asset");
        menu.controls.Add(new Menu.Control { name = "Options", type = Menu.Control.ControlType.SubMenu, subMenu = sub,
            icon = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/HumanoidDiffuse.asset") });
        AssetDatabase.CreateAsset(menu, "Assets/Options.asset");
        descriptor.customExpressions = true;
        descriptor.expressionParameters = parameters;
        descriptor.expressionsMenu = menu;
    }

    public static void Verify(GameObject root)
    {
        var stations = root.GetComponentsInChildren<VRCStation>(true);
        if (stations.Length != 2 || !stations[0].animatorController ||
            stations[0].animatorController != stations[1].animatorController ||
            stations[0].animatorController.animationClips.Single().name != "Stride0" ||
            stations[0].canUseStationFromStation || !stations[1].canUseStationFromStation ||
            stations.Any(s => !s.seated || !s.stationEnterPlayerLocation || !s.stationExitPlayerLocation ||
                s.stationEnterPlayerLocation != s.transform.Find("Enter") ||
                s.stationExitPlayerLocation != s.transform.Find("Exit") ||
                s.stationEnterPlayerLocation.localPosition != Vector3.up * .5f ||
                s.stationExitPlayerLocation.localPosition != Vector3.forward * .75f))
            throw new InvalidDataException("Incorrect station locations, options or shared controller.");
        var descriptor = root.GetComponent<VRCAvatarDescriptor>();
        var layer = descriptor.baseAnimationLayers[0];
        var mask = layer.mask;
        if (layer.isDefault || !layer.animatorController || !mask || mask.transformCount != 2 ||
            mask.GetHumanoidBodyPartActive(AvatarMaskBodyPart.RightArm) || !mask.GetHumanoidBodyPartActive(AvatarMaskBodyPart.LeftArm) ||
            mask.GetTransformPath(1) != "Marker" || mask.GetTransformActive(1))
            throw new InvalidDataException("Incorrect base controller or mask.");
        var clips = layer.animatorController.animationClips;
        if (clips.Length != 12 || clips[0] != clips[8] || clips[1] != clips[9] ||
            clips[0] != clips[10] || clips[1] != clips[11])
            throw new InvalidDataException("The ordered controller clip table must retain repeated blend tree motions.");
        var control = descriptor.expressionsMenu.controls.Single();
        var parameter = descriptor.expressionParameters.parameters.Single();
        if (descriptor.expressionsMenu.name != "Options" || descriptor.expressionParameters.name != "Parameters" ||
            !descriptor.customExpressions || !control.icon || !control.subMenu || control.subMenu.name != "Toggle" ||
            control.subMenu.controls.Single().parameter.name != "Show" ||
            parameter.name != "Show" || parameter.valueType != Parameters.ValueType.Bool || !parameter.networkSynced || !parameter.saved)
            throw new InvalidDataException("Invalid expression menu or parameters.");
        Debug.Log("HUMANOID_EXPRESSIONS_OK");

        var reference = Object.Instantiate(root);
        try
        {
            Animator Start(GameObject obj, RuntimeAnimatorController controller)
            {
                var animator = obj.GetComponent<Animator>();
                animator.runtimeAnimatorController = controller;
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                animator.Rebind();
                animator.Update(0);
                return animator;
            }
            var expected = Start(reference, AssetDatabase.LoadAssetAtPath<AnimatorController>(Path));
            var actual = Start(root, layer.animatorController);
            var locomotion = actual.GetBehaviour<VRCAnimatorLocomotionControl>();
            if (!locomotion || !locomotion.disableLocomotion || locomotion.debugString != "Sample locomotion")
                throw new InvalidDataException("Missing locomotion control.");
            var layerControl = actual.GetBehaviour<VRCAnimatorLayerControl>();
            if (!layerControl || layerControl.goalWeight != .625f || layerControl.layer != 1 ||
                actual.GetBehaviour<VRCAnimatorTrackingControl>()?.debugString != "Sample tracking")
                throw new InvalidDataException("Missing SDK state behaviour.");
            void Compare(string name, float x, float y, int mode, bool done = false)
            {
                foreach (var a in new[] { expected, actual })
                {
                    a.SetFloat("X", x);
                    a.SetFloat("Y", y);
                    a.SetInteger("Mode", mode);
                    if (done) a.SetTrigger("Done");
                    a.Update(0);
                    a.Update(.05f);
                }
                if (!expected.GetCurrentAnimatorStateInfo(0).IsName(name) || !actual.GetCurrentAnimatorStateInfo(0).IsName(name))
                    throw new InvalidDataException($"Incorrect base state for {name}.");
                var left = expected.transform.Find("Marker").localPosition;
                var right = actual.transform.Find("Marker").localPosition;
                float angle = Quaternion.Angle(expected.GetBoneTransform(HumanBodyBones.LeftUpperArm).localRotation,
                    actual.GetBoneTransform(HumanBodyBones.LeftUpperArm).localRotation);
                if (!(Vector3.Distance(left, right) < .001f) || !(angle < .1f))
                    throw new InvalidDataException($"Unexpected {name} at {x}/{y}, expected {left:F5}, got {right:F5}, arm delta {angle}.");
            }
            Compare("Walk", 0, 0, 0);
            Compare("Walk", .5f, .375f, 0);
            Compare("Walk", 1.75f, .25f, 0);
            Compare("Walk", -.5f, -.5f, 0);
            Compare("Pose", .25f, .75f, 1);
            Compare("Walk", .75f, 0, 0, true);
            Compare("Mix", .25f, .75f, 2);
            Debug.Log("HUMANOID_MOTION_OK");

            var seated = Start(root, stations[0].animatorController);
            seated.Update(.5f);
            var marker = root.transform.Find("Marker").localPosition;
            if (!(Vector3.Distance(marker, new Vector3(.25f, 0, .25f)) < .001f))
                throw new InvalidDataException($"Unexpected station motion at half a second: {marker:F5}.");
            Debug.Log("HUMANOID_STATIONS_OK");
        }
        finally { Object.DestroyImmediate(reference); }
    }
}
