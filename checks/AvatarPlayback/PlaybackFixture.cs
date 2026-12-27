// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Unilacrum;
using Unilacrum.Unity;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Dynamics.PhysBone.Components;

// All inputs here belong to the temporary test project. The importer receives
// only text assets, a generated icon, and the SDK's script references.
public static class PlaybackFixture
{
    public static void Create()
    {
        using var stream = File.OpenRead("straight.ulac");
        using var sample = UnityScene.Export(ScenePackage.Read(stream));
        var root = sample.Roots.Single();
        var animator = root.GetComponent<Animator>();
        var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
        var head = animator.GetBoneTransform(HumanBodyBones.Head);
        GameObject Child(Transform parent, string name)
        {
            var obj = new GameObject(name);
            obj.transform.SetParent(parent, false);
            return obj;
        }
        var body = Child(root.transform, "Body").AddComponent<SkinnedMeshRenderer>();
        body.bones = new[] { hips };
        body.rootBone = hips;
        body.localBounds = new Bounds(Vector3.up, Vector3.one * 2);
        var normal = new Material(Shader.Find("Standard"));
        var alternate = new Material(normal) { color = Color.red };
        AssetDatabase.CreateAsset(normal, "Assets/Normal.mat");
        AssetDatabase.CreateAsset(alternate, "Assets/Alternate.mat");
        body.sharedMaterial = normal;
        var descriptor = root.AddComponent<VRCAvatarDescriptor>();
        descriptor.ViewPosition = Vector3.up * 1.5f;
        descriptor.VisemeSkinnedMesh = body;

        var chain = Child(head, "Chain").transform;
        Child(chain, "Tip").transform.localPosition = Vector3.up * .125f;
        var ignored = Child(chain, "Ignored").transform;
        var physics = Child(root.transform, "Dynamics").AddComponent<VRCPhysBone>();
        var owner = Child(root.transform, "Colliders");
        var small = owner.AddComponent<VRCPhysBoneCollider>();
        var large = owner.AddComponent<VRCPhysBoneCollider>();
        small.rootTransform = head;
        small.enabled = false;
        small.radius = .03f;
        large.rootTransform = hips;
        large.radius = .06f;
        physics.rootTransform = chain;
        physics.ignoreTransforms.Add(ignored);
        physics.colliders.Add(large);
        physics.colliders.Add(small);
        physics.pull = .375f;
        physics.pullCurve = AnimationCurve.Linear(0, .25f, 1, .75f);
        physics.parameter = "Flex";
        Child(root.transform, "Indicator");
        var controller = AnimatorController.CreateAnimatorControllerAtPath("Assets/Switch.controller");
        controller.AddParameter("Show", AnimatorControllerParameterType.Bool);
        controller.AddParameter("Flex_Stretch", AnimatorControllerParameterType.Float);
        var machine = controller.layers[0].stateMachine;
        AnimatorState State(string name, bool on)
        {
            var state = machine.AddState(name);
            var clip = new AnimationClip { frameRate = 30 };
            void Set(string path, System.Type type, string property, AnimationCurve value) =>
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, type, property), value);
            var enabled = AnimationCurve.Constant(0, 1, on ? 1 : 0);
            Set("Dynamics", typeof(VRCPhysBone), "m_Enabled", enabled);
            Set("Indicator", typeof(GameObject), "m_IsActive", enabled);
            Set("Body", typeof(SkinnedMeshRenderer), "blendShape.Smile",
                on ? AnimationCurve.Linear(0, 20, 1, 80) : AnimationCurve.Constant(0, 1, 0));
            var slot = EditorCurveBinding.PPtrCurve("Body", typeof(Renderer), "m_Materials.Array.data[0]");
            AnimationUtility.SetObjectReferenceCurve(clip, slot, new[] {
                new ObjectReferenceKeyframe { time = 0, value = on ? alternate : normal },
                new ObjectReferenceKeyframe { time = .75f, value = normal }
            });
            AssetDatabase.CreateAsset(clip, "Assets/" + name + ".anim");
            state.motion = clip;
            return state;
        }
        var idle = State("Rest", false);
        var active = State("Bend", true);
        machine.defaultState = idle;
        active.timeParameter = "Flex_Stretch";
        active.timeParameterActive = true;
        var driver = active.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
        driver.localOnly = true;
        driver.parameters.Add(new VRC.SDKBase.VRC_AvatarParameterDriver.Parameter { name = "Example", value = .75f });
        void Transition(AnimatorState from, AnimatorState to, AnimatorConditionMode mode)
        {
            var change = from.AddTransition(to);
            change.duration = 0;
            change.hasExitTime = false;
            change.AddCondition(mode, 0, "Show");
        }
        Transition(idle, active, AnimatorConditionMode.If);
        Transition(active, idle, AnimatorConditionMode.IfNot);
        VRCAvatarDescriptor.CustomAnimLayer Layer(int type) => new VRCAvatarDescriptor.CustomAnimLayer {
            type = (VRCAvatarDescriptor.AnimLayerType)type, isDefault = type != 5,
            animatorController = type == 5 ? controller : null
        };
        descriptor.customizeAnimationLayers = true;
        descriptor.baseAnimationLayers = new[] { 0, 2, 3, 4, 5 }.Select(Layer).ToArray();
        descriptor.specialAnimationLayers = new[] { 6, 7, 8 }.Select(Layer).ToArray();
        ControllerSample.Create(descriptor);
        var icon = new Texture2D(2, 2);
        icon.SetPixels(new[] { Color.red, Color.yellow, Color.blue, Color.green });
        icon.Apply();
        File.WriteAllBytes("Assets/Switch.png", icon.EncodeToPNG());
        Object.DestroyImmediate(icon);
        AssetDatabase.ImportAsset("Assets/Switch.png");
        descriptor.expressionsMenu.controls[0].icon = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Switch.png");
        EditorUtility.SetDirty(descriptor.expressionsMenu);
        animator.runtimeAnimatorController = controller;
        animator.avatar = null;
        PrefabUtility.SaveAsPrefabAsset(root, "Assets/Playback.prefab");
        AssetDatabase.SaveAssets();

        // The temporary project uses local file: packages. Recreate only
        // GUID-to-filename associations for the two script metadata entries.
        Directory.CreateDirectory("Source/Packages");
        foreach (MonoBehaviour component in new MonoBehaviour[] { descriptor, physics })
        {
            string path = AssetDatabase.GetAssetPath(MonoScript.FromMonoBehaviour(component));
            File.WriteAllText("Source/Packages/" + Path.GetFileName(path) + ".meta", "guid: " + AssetDatabase.AssetPathToGUID(path));
        }
        Debug.Log("PLAYBACK_SOURCE_OK");
    }

    public static void Verify()
    {
        var bundle = AssetBundle.LoadFromFile("Playback.vrca");
        if (!bundle) throw new InvalidDataException("Cannot open synthetic avatar.");
        try
        {
            var prefab = bundle.LoadAsset<GameObject>(bundle.GetAllAssetNames().Single());
            var root = Object.Instantiate(prefab);
            try
            {
                var animator = root.GetComponent<Animator>();
                var avatar = root.GetComponent<VRCAvatarDescriptor>();
                var physics = root.GetComponentInChildren<VRCPhysBone>(true);
                var colliders = root.GetComponentsInChildren<VRCPhysBoneCollider>(true);
                var head = animator.GetBoneTransform(HumanBodyBones.Head);
                if (!animator.isHuman || !physics || physics.rootTransform != head.Find("Chain") ||
                    physics.ignoreTransforms.Single() != head.Find("Chain/Ignored") ||
                    physics.colliders.Count != 2 || colliders.Length != 2 || physics.colliders[0] != colliders[1] ||
                    physics.colliders[1] != colliders[0] || colliders[0].enabled || !colliders[1].enabled ||
                    colliders[0].rootTransform != head || colliders[1].rootTransform != animator.GetBoneTransform(HumanBodyBones.Hips) ||
                    physics.pull != .375f || physics.parameter != "Flex" || Mathf.Abs(physics.pullCurve.Evaluate(.25f) - .375f) > .001f)
                    throw new InvalidDataException("Incorrect PhysBone, curve or shared-owner colliders.");
                using var saved = new SerializedObject(avatar);
                var ids = saved.FindProperty("networkIDs");
                if (ids.arraySize != 1 || ids.GetArrayElementAtIndex(0).FindPropertyRelative("gameObject").objectReferenceValue != physics.gameObject)
                    throw new InvalidDataException("Missing PhysBone network ID.");
                Debug.Log("PLAYBACK_PHYSBONE_OK");
                var fx = avatar.baseAnimationLayers.Single(l => (int)l.type == 5);
                if (fx.isDefault || !fx.animatorController || animator.runtimeAnimatorController != fx.animatorController)
                    throw new InvalidDataException("Incorrect shared FX controller.");
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                animator.Rebind();
                animator.Update(0);
                var driver = animator.GetBehaviour<VRCAvatarParameterDriver>();
                if (!driver || !driver.localOnly || driver.parameters.Single().value != .75f)
                    throw new InvalidDataException("Incorrect parameter driver.");
                var body = avatar.VisemeSkinnedMesh;
                var indicator = root.transform.Find("Indicator").gameObject;
                void Check(bool on, float stretch)
                {
                    animator.SetBool("Show", on);
                    animator.SetFloat("Flex_Stretch", stretch);
                    animator.Update(0);
                    animator.Update(.1f);
                    float shape = on ? 20 + 60 * stretch : 0;
                    bool swap = on && stretch < .75f;
                    if (!animator.GetCurrentAnimatorStateInfo(0).IsName(on ? "Bend" : "Rest") ||
                        physics.enabled != on || indicator.activeSelf != on || Mathf.Abs(body.GetBlendShapeWeight(0) - shape) > .01f ||
                        (body.sharedMaterial.GetColor("_Color") == Color.red) != swap)
                        throw new InvalidDataException($"Unexpected playback at {on}/{stretch}. " +
                            $"Physics {physics.enabled}, indicator {indicator.activeSelf}, shape {body.GetBlendShapeWeight(0)}, material {body.sharedMaterial.color}");
                }
                Check(false, 0);
                Check(true, .25f);
                Check(true, .875f);
                Check(false, .5f);
                Debug.Log("PLAYBACK_FX_OK");
                ControllerSample.Verify(root);
            }
            finally { Object.DestroyImmediate(root); }
        }
        finally { bundle.Unload(true); }
        Debug.Log("PLAYBACK_BUNDLE_OK");
    }
}
