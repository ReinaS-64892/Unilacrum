// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Dynamics.PhysBone.Components;

public static class PlaybackSample
{
    public static void Create(VRCAvatarDescriptor descriptor)
    {
        var indicator = new GameObject("Indicator");
        indicator.transform.SetParent(descriptor.transform, false);
        var controller = AnimatorController.CreateAnimatorControllerAtPath("Assets/SampleFX.controller");
        controller.AddParameter("Show", AnimatorControllerParameterType.Bool);
        controller.AddParameter("SampleMotion_Stretch", AnimatorControllerParameterType.Float);
        var machine = controller.layers[0].stateMachine;
        var idle = machine.AddState("Idle");
        var active = machine.AddState("Sweep");
        active.timeParameter = "SampleMotion_Stretch";
        active.timeParameterActive = true;
        machine.defaultState = idle;
        var normal = descriptor.VisemeSkinnedMesh.sharedMaterials;
        var alternate = new Material(normal[0]) { name = "Alternate" };
        alternate.SetColor("_Color", new Color(.75f, .125f, .25f, 1));
        AssetDatabase.CreateAsset(alternate, "Assets/Alternate.mat");
        AnimationClip Motion(string name, float start, float stop, bool on)
        {
            var clip = new AnimationClip { name = name, frameRate = 30 };
            clip.SetCurve("Sound", typeof(AudioSource), "m_Volume", AnimationCurve.Linear(0, start, 1, stop));
            clip.SetCurve("Sound", typeof(AudioSource), "m_Enabled", AnimationCurve.Constant(0, 1, on ? 1 : 0));
            clip.SetCurve("Dynamics", typeof(VRCPhysBone), "m_Enabled", AnimationCurve.Constant(0, 1, on ? 1 : 0));
            clip.SetCurve("Effect", typeof(ParticleSystem), "EmissionModule.enabled", AnimationCurve.Constant(0, 1, on ? 1 : 0));
            clip.SetCurve("Indicator", typeof(GameObject), "m_IsActive", AnimationCurve.Constant(0, 1, on ? 1 : 0));
            clip.SetCurve("Body", typeof(SkinnedMeshRenderer), "blendShape." + HumanoidSample.ShapeName,
                AnimationCurve.Linear(0, start * 100, 1, stop * 100));
            for (int i = 0; i < 2; i++)
            {
                var slot = EditorCurveBinding.PPtrCurve("Body", typeof(Renderer), $"m_Materials.Array.data[{i}]");
                var first = on ? alternate : normal[i];
                AnimationUtility.SetObjectReferenceCurve(clip, slot, new[] {
                    new ObjectReferenceKeyframe { time = 0, value = first },
                    new ObjectReferenceKeyframe { time = .35f, value = normal[i] },
                    new ObjectReferenceKeyframe { time = .65f, value = first }
                });
            }
            AssetDatabase.CreateAsset(clip, "Assets/" + name + ".anim");
            return clip;
        }
        idle.motion = Motion("Rest", .125f, .125f, false);
        active.motion = Motion("Ramp", .25f, .75f, true);
        void To(AnimatorState from, AnimatorState to, AnimatorConditionMode mode)
        {
            var t = from.AddTransition(to);
            t.duration = 0;
            t.hasExitTime = false;
            t.AddCondition(mode, 0, "Show");
        }
        To(idle, active, AnimatorConditionMode.If);
        To(active, idle, AnimatorConditionMode.IfNot);
        VRCAvatarDescriptor.CustomAnimLayer Layer(int type) => new VRCAvatarDescriptor.CustomAnimLayer {
            type = (VRCAvatarDescriptor.AnimLayerType)type, isDefault = type != 5,
            animatorController = type == 5 ? controller : null
        };
        descriptor.customizeAnimationLayers = true;
        descriptor.baseAnimationLayers = new[] { 0, 2, 3, 4, 5 }.Select(Layer).ToArray();
        descriptor.specialAnimationLayers = new[] { 6, 7, 8 }.Select(Layer).ToArray();
    }

    public static void Verify(GameObject root)
    {
        var descriptor = root.GetComponent<VRCAvatarDescriptor>();
        var fx = descriptor.baseAnimationLayers.Single(l => (int)l.type == 5);
        var controller = fx.animatorController;
        if (!descriptor.customizeAnimationLayers || fx.isDefault || !controller)
            throw new InvalidDataException("Missing custom FX controller.");
        var animator = root.GetComponent<Animator>();
        var skin = root.GetComponentInChildren<SkinnedMeshRenderer>();
        var normal = skin.sharedMaterials;
        animator.runtimeAnimatorController = controller;
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        animator.Rebind();
        animator.Update(0);
        if (animator.layerCount != 1 || animator.GetLayerName(0) != "Base Layer" ||
            animator.parameters.Single(p => p.name == "Show").type != AnimatorControllerParameterType.Bool)
            throw new InvalidDataException("Incorrect FX layer or parameter.");
        var indicator = root.transform.Find("Indicator").gameObject;
        var audio = root.transform.Find("Sound").GetComponent<AudioSource>();
        var physics = root.transform.Find("Dynamics").GetComponent<VRCPhysBone>();
        var effect = root.transform.Find("Effect").GetComponent<ParticleSystem>();
        void Check(string state, float value, bool active, bool swap = false)
        {
            var current = skin.sharedMaterials;
            if (swap ? current[0] != current[1] || current[0] == normal[0] || current[0] == normal[1] ||
                current[0].GetColor("_Color") != new Color(.75f, .125f, .25f, 1) : !normal.SequenceEqual(current))
                throw new InvalidDataException($"Incorrect material slots for {state} at volume {value}.");
            if (!animator.GetCurrentAnimatorStateInfo(0).IsName(state) || indicator.activeSelf != active ||
                audio.enabled != active || physics.enabled != active || effect.emission.enabled != active ||
                Mathf.Abs(audio.volume - value) > .001f || Mathf.Abs(skin.GetBlendShapeWeight(0) - value * 100) > .01f)
                throw new InvalidDataException($"Incorrect {state} playback. Active {indicator.activeSelf}, " +
                    $"audio {audio.enabled}, physics {physics.enabled}, emission {effect.emission.enabled}, " +
                    $"volume {audio.volume}, shape {skin.GetBlendShapeWeight(0)}.");
        }
        Check("Idle", .125f, false);
        animator.SetBool("Show", true);
        animator.SetFloat("SampleMotion_Stretch", .5f);
        animator.Update(0);
        animator.Update(.1f);
        Check("Sweep", .5f, true);
        animator.SetFloat("SampleMotion_Stretch", .125f);
        animator.Update(.1f);
        Check("Sweep", .3125f, true, true);
        animator.SetFloat("SampleMotion_Stretch", .875f);
        animator.Update(.1f);
        Check("Sweep", .6875f, true, true);
        animator.SetBool("Show", false);
        animator.Update(0);
        animator.Update(.1f);
        Check("Idle", .125f, false);
        Debug.Log("HUMANOID_MATERIAL_SWAP_OK");
        Debug.Log("HUMANOID_PLAYBACK_OK");
    }
}
