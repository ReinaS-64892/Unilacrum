// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDKBase;

public static class HumanoidSample
{
    public static bool UseLayers => System.Environment.GetEnvironmentVariable("ULAC_SHADER_PROFILE") == "sample";
    public const string ScenePath = "Assets/Humanoid.unity";
    public const string ShapeName = "Open";
    public const int VisemeCount = 15;
    public static readonly Vector3 ViewPosition = new Vector3(.125f, 1.6f, .25f);
    public static readonly Vector2 TextureScale = new Vector2(.5f, .75f);
    public static readonly Vector2 TextureOffset = new Vector2(.125f, .25f);
    public static readonly Color FirstColor = new Color(.5f, .75f, 1, 1);
    public static readonly Color SecondColor = new Color(1, .5f, .25f, 1);
    public static readonly Color32[] Pixels = {
        new Color32(255, 32, 64, 255), new Color32(0, 255, 96, 192),
        new Color32(64, 96, 255, 128), new Color32(255, 224, 128, 64)
    };

    public static void Create() => BuildSample(false);
    public static void CreateComparison() => BuildSample(true);

    static void BuildSample(bool saveBasic)
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var root = new GameObject("Sample");
        Transform Joint(string name, Transform parent, float x, float y, float z = 0)
        {
            var t = new GameObject(name).transform;
            t.SetParent(parent, false);
            t.localPosition = new Vector3(x, y, z);
            return t;
        }
        var hips = Joint("Hips", root.transform, 0, .95f);
        var spine = Joint("Spine", hips, 0, .18f);
        var chest = Joint("Chest", spine, 0, .2f);
        var neck = Joint("Neck", chest, 0, .2f);
        Joint("Head", neck, 0, .12f);
        foreach (var side in new[] { "Left", "Right" })
        {
            int x = side == "Left" ? 1 : -1;
            var thigh = Joint(side + "UpperLeg", hips, x * .1f, -.05f);
            var leg = Joint(side + "LowerLeg", thigh, 0, -.42f, .02f);
            var foot = Joint(side + "Foot", leg, 0, -.4f, -.02f);
            Joint(side + "Toes", foot, 0, -.05f, .15f);
            var shoulder = Joint(side + "Shoulder", chest, x * .06f, .15f);
            var arm = Joint(side + "UpperArm", shoulder, x * .13f, 0);
            var elbow = Joint(side + "LowerArm", arm, x * .29f, 0);
            Joint(side + "Hand", elbow, x * .26f, 0);
        }
        var bones = root.GetComponentsInChildren<Transform>();
        var desc = new HumanDescription {
            skeleton = bones.Select(t => new SkeletonBone {
                name = t.name, position = t.localPosition, rotation = t.localRotation, scale = t.localScale
            }).ToArray(),
            human = bones.Skip(1).Select(t => new HumanBone {
                boneName = t.name, humanName = t.name, limit = new HumanLimit { useDefaultValues = true }
            }).ToArray(),
            upperArmTwist = .5f, lowerArmTwist = .5f, upperLegTwist = .5f, lowerLegTwist = .5f,
            armStretch = .05f, legStretch = .05f
        };
        var avatar = AvatarBuilder.BuildHumanAvatar(root, desc);
        if (!avatar || !avatar.isHuman || !avatar.isValid) throw new InvalidDataException("Invalid sample rig.");
        avatar.name = "LocalTestRig";
        AssetDatabase.CreateAsset(avatar, "Assets/LocalTestRig.asset");
        root.AddComponent<VRC.Core.PipelineManager>();
        var animator = root.AddComponent<Animator>();
        animator.avatar = avatar;
        animator.keepAnimatorStateOnDisable = true;
        animator.Rebind();
        var head = animator.GetBoneTransform(HumanBodyBones.Head);
        if (!head || animator.humanScale <= 0 || head.position.y <= hips.position.y)
            throw new InvalidDataException("Expected an upright Humanoid rig.");
        var body = new GameObject("Body").transform;
        body.SetParent(root.transform, false);

        var mesh = new Mesh { name = "HumanoidTriangle" };
        mesh.vertices = new[] {
            new Vector3(-.25f, .875f, .125f), new Vector3(.25f, .875f, .125f), new Vector3(0, 1.375f, .125f)
        };
        mesh.uv = new[] { Vector2.zero, Vector2.right, Vector2.up };
        mesh.triangles = new[] { 0, 1, 2 };
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        mesh.bindposes = new[] { hips.worldToLocalMatrix * body.localToWorldMatrix };
        var hipWeight = new BoneWeight { boneIndex0 = 0, weight0 = 1 };
        mesh.boneWeights = new[] { hipWeight, hipWeight, hipWeight };
        mesh.AddBlendShapeFrame(ShapeName, 100,
            new[] { Vector3.zero, Vector3.zero, new Vector3(0, .125f, 0) }, null, null);
        AssetDatabase.CreateAsset(mesh, "Assets/HumanoidTriangle.asset");

        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = "HumanoidDiffuse" };
        texture.wrapModeU = TextureWrapMode.Clamp;
        texture.wrapModeV = TextureWrapMode.Repeat;
        texture.wrapModeW = TextureWrapMode.Mirror;
        texture.SetPixels32(Pixels);
        texture.Apply();
        AssetDatabase.CreateAsset(texture, "Assets/HumanoidDiffuse.asset");

        var shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/AvatarDiffuse.shader");
        if (!shader) throw new InvalidDataException("Missing the sample's AvatarDiffuse shader.");
        var first = new Material(shader) { name = "HumanoidTextured", doubleSidedGI = true };
        first.SetColor("_Color", FirstColor);
        first.SetTexture("_MainTex", texture);
        first.SetTextureScale("_MainTex", TextureScale);
        first.SetTextureOffset("_MainTex", TextureOffset);
        // A previous shader can leave saved texture entries on a material.
        // The player only keeps slots declared by the current shader.
        using (var state = new SerializedObject(first))
        {
            using var slots = state.FindProperty("m_SavedProperties.m_TexEnvs");
            int next = slots.arraySize;
            slots.arraySize = next + 1;
            using var old = slots.GetArrayElementAtIndex(next);
            using var key = old.FindPropertyRelative("first");
            key.stringValue = "_PreviousTexture";
            state.ApplyModifiedPropertiesWithoutUndo();
        }
        AssetDatabase.CreateAsset(first, "Assets/HumanoidTextured.mat");

        var skin = body.gameObject.AddComponent<SkinnedMeshRenderer>();
        skin.sharedMesh = mesh;
        skin.rootBone = hips;
        skin.bones = new[] { hips };
        skin.probeAnchor = hips;
        skin.sortingOrder = -7;
        skin.allowOcclusionWhenDynamic = false;
        skin.SetBlendShapeWeight(0, 25);
        var descriptor = root.AddComponent<VRCAvatarDescriptor>();
        descriptor.ViewPosition = ViewPosition;
        descriptor.lipSync = VRC_AvatarDescriptor.LipSyncStyle.VisemeBlendShape;
        descriptor.VisemeSkinnedMesh = skin;
        descriptor.VisemeBlendShapes = Enumerable.Repeat(ShapeName, VisemeCount).ToArray();
        if (saveBasic)
        {
            skin.sharedMaterial = first;
            if (!EditorSceneManager.SaveScene(scene, "Assets/HumanoidBasic.unity", true))
                throw new IOException("Cannot save the basic Humanoid comparison scene.");
        }

        if (UseLayers) shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/AvatarLayers.shader");
        if (!shader) throw new InvalidDataException("Missing the sample's AvatarLayers shader.");
        var second = new Material(shader) { name = "HumanoidOverlay" };
        second.SetColor("_Color", SecondColor);
        var monitor = Joint("Monitor", root.transform, 0, 1).gameObject;
        monitor.SetActive(false);
        var target = new RenderTexture(128, 64, 24, RenderTextureFormat.ARGB32) {
            name = "MonitorTarget", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Point,
            useMipMap = true, autoGenerateMips = false
        };
        AssetDatabase.CreateAsset(target, "Assets/MonitorTarget.renderTexture");
        var camera = monitor.AddComponent<Camera>();
        camera.enabled = false;
        camera.targetTexture = target;
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = Color.magenta;
        camera.rect = new Rect(.25f, .125f, .5f, .75f);
        camera.orthographic = true;
        camera.orthographicSize = 1.5f;
        camera.fieldOfView = 42;
        camera.cullingMask = 1 << 9;
        camera.allowHDR = false;
        camera.depth = -3;
        var light = monitor.AddComponent<Light>();
        light.type = LightType.Spot;
        light.color = Color.cyan;
        light.intensity = 2.5f;
        light.range = 6;
        light.spotAngle = 56;
        light.innerSpotAngle = 21;
        light.shadows = LightShadows.Hard;
        light.shadowStrength = .75f;
        light.cullingMask = 1 << 11;
        light.cookie = texture;
        if (UseLayers)
        {
            second.SetTexture("_Monitor", target);
            second.SetTextureScale("_Monitor", TextureScale);
            second.SetTextureOffset("_Monitor", TextureOffset);
            second.renderQueue = 2505;
            second.SetTexture("_Mask", texture);
            second.SetTextureScale("_Mask", TextureScale);
            second.SetTextureOffset("_Mask", TextureOffset);
            second.SetFloat("_Gain", .625f);
            second.SetFloat("_SrcBlend", 0);
            second.SetFloat("_DstBlend", 3);
            second.SetFloat("_Ref", 73);
            second.SetOverrideTag("RenderType", "Transparent");
        }
        AssetDatabase.CreateAsset(second, "Assets/HumanoidSolid.mat");

        // The second material deliberately shares the only submesh.
        skin.sharedMaterials = new[] { first, second };

        DynamicsSample.Create(root.transform, head, skin);
        AudioSample.Create(root.transform);
        PlaybackSample.Create(descriptor);
        ControllerSample.Create(descriptor);
        ParticleSample.Create(root.transform, skin, texture);
        ConfigureDescriptor(descriptor, head, skin);
        AssetDatabase.SaveAssets();
        if (UseLayers && !PrefabUtility.SaveAsPrefabAsset(root, "Assets/Humanoid.prefab"))
            throw new IOException("Cannot save the Humanoid sample prefab.");
        if (!EditorSceneManager.SaveScene(scene, ScenePath))
            throw new IOException("Cannot save the Humanoid sample scene.");
    }

    // Leave eye and face tracking inactive. Their serialized configuration
    // should survive a build even while the associated UI is hidden.
    public static void ConfigureDescriptor(VRCAvatarDescriptor descriptor, Transform head, SkinnedMeshRenderer skin)
    {
        using var data = new SerializedObject(descriptor);
        SerializedProperty Property(string path) => data.FindProperty(path) ??
            throw new InvalidDataException("Missing descriptor property " + path);
        SerializedProperty First(string path)
        {
            var array = Property(path);
            array.arraySize = 1;
            return array.GetArrayElementAtIndex(0);
        }
        Property("ScaleIPD").boolValue = false;
        Property("portraitCameraPositionOffset").vector3Value = new Vector3(.125f, -.25f, .5f);
        Property("portraitCameraRotationOffset").quaternionValue = Quaternion.Euler(12, 24, 0);
        const string eyes = "customEyeLookSettings.";
        Property(eyes + "eyeMovement.confidence").floatValue = .25f;
        Property(eyes + "eyeMovement.excitement").floatValue = .75f;
        Property(eyes + "leftEye").objectReferenceValue = head;
        Property(eyes + "eyesLookingUp.linked").boolValue = false;
        Property(eyes + "eyesLookingUp.left").quaternionValue = Quaternion.Euler(-15, 0, 0);
        Property(eyes + "eyelidsSkinnedMesh").objectReferenceValue = skin;
        First(eyes + "eyelidsBlendshapes").intValue = 0;
        First("faceTrackingMeshes").objectReferenceValue = skin;
        const string set = "faceTrackingBlendshapesSetList";
        First(set).FindPropertyRelative("setName").stringValue = "Smile";
        const string weights = set + ".Array.data[0].";
        Property(weights + "setWeight").floatValue = .375f;
        First(weights + "faceTrackingBlendshapeNames").stringValue = ShapeName;
        First(weights + "faceTrackingBlendshapeMultipliers").floatValue = .875f;
        const string behaviors = "faceTrackingParameterBehaviors";
        First(behaviors).FindPropertyRelative("outputParameterName").stringValue = "SampleSmile";
        const string inputs = behaviors + ".Array.data[0].";
        First(inputs + "inputTrackingKeys").intValue = 1;
        First(inputs + "inputTrackingKeyNames").stringValue = "Smile";
        First(inputs + "inputInverted").boolValue = true;
        Property(inputs + "combineMode").intValue = 1;
        Property("visemeDampenAmount").floatValue = .625f;
        data.ApplyModifiedPropertiesWithoutUndo();
        using var bone = new SerializedObject(descriptor.GetComponentInChildren<VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone>(true));
        bone.FindProperty("foldout_forces").boolValue = false;
        bone.FindProperty("foldout_gizmos").boolValue = true;
        bone.FindProperty("boneOpacity").floatValue = .375f;
        bone.FindProperty("limitOpacity").floatValue = .625f;
        bone.ApplyModifiedPropertiesWithoutUndo();
    }
}
