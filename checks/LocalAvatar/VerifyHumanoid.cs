// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDKBase;

public static class VerifyHumanoid
{
    static bool UnusedBone => System.Environment.GetEnvironmentVariable("ULAC_TEST_GENERATED") == "1";

    static Color ReadColor(Material material)
    {
        if (material.HasProperty("_Color")) return material.GetColor("_Color");

        // The null graphics device can hide shader properties in batch mode.
        using var saved = new SerializedObject(material);
        using var colors = saved.FindProperty("m_SavedProperties.m_Colors");
        for (int i = 0; i < colors.arraySize; i++)
        {
            using var entry = colors.GetArrayElementAtIndex(i);
            using var name = entry.FindPropertyRelative("first");
            if (name.stringValue != "_Color") continue;
            using var value = entry.FindPropertyRelative("second");
            return value.colorValue;
        }
        throw new InvalidDataException("Missing saved material color.");
    }

    internal static (Texture Image, Vector2 Scale, Vector2 Offset) ReadTexture(Material material, string property)
    {
        if (material.HasProperty(property))
            return (material.GetTexture(property), material.GetTextureScale(property),
                material.GetTextureOffset(property));

        using var saved = new SerializedObject(material);
        using var textures = saved.FindProperty("m_SavedProperties.m_TexEnvs");
        for (int i = 0; i < textures.arraySize; i++)
        {
            using var entry = textures.GetArrayElementAtIndex(i);
            using var name = entry.FindPropertyRelative("first");
            if (name.stringValue != property) continue;
            using var value = entry.FindPropertyRelative("second");
            using var texture = value.FindPropertyRelative("m_Texture");
            using var scale = value.FindPropertyRelative("m_Scale");
            using var offset = value.FindPropertyRelative("m_Offset");
            return ((Texture)texture.objectReferenceValue, scale.vector2Value, offset.vector2Value);
        }
        throw new InvalidDataException($"Missing saved texture binding {property}.");
    }

    static void VerifyLayers(Material material, Texture2D expectedImage, Shader diffuse)
    {
        var (image, scale, offset) = ReadTexture(material, "_Mask");
        if (image != expectedImage || scale != HumanoidSample.TextureScale || offset != HumanoidSample.TextureOffset ||
            material.rawRenderQueue != 2505 || material.renderQueue != 2505 || material.GetTag("RenderType", false) != "Transparent")
            throw new InvalidDataException("Missing shared mask, UVs, queue or tag.");
        using var saved = new SerializedObject(material);
        using var floats = saved.FindProperty("m_SavedProperties.m_Floats");
        float Value(string property)
        {
            for (int i = 0; i < floats.arraySize; i++)
            {
                using var entry = floats.GetArrayElementAtIndex(i);
                using var name = entry.FindPropertyRelative("first");
                if (name.stringValue != property) continue;
                using var value = entry.FindPropertyRelative("second");
                return value.floatValue;
            }
            throw new InvalidDataException($"Missing saved float {property}.");
        }
        if (Value("_Gain") != .625f || Value("_SrcBlend") != 0 || Value("_DstBlend") != 3 || Value("_Ref") != 73)
            throw new InvalidDataException("Wrong shader property values.");
        using var shader = new SerializedObject(material.shader);
        using var passes = shader.FindProperty("m_ParsedForm.m_SubShaders.Array.data[0].m_Passes");
        if (passes == null || passes.arraySize != 4) throw new InvalidDataException("Expected four shader passes.");
        using var grab = passes.GetArrayElementAtIndex(0);
        if (grab.FindPropertyRelative("m_Type").intValue != 2 ||
            grab.FindPropertyRelative("m_TextureName").stringValue != "_LayerBackdrop")
            throw new InvalidDataException("Missing named GrabPass.");
        using var layer = passes.GetArrayElementAtIndex(1);
        using var shared = passes.GetArrayElementAtIndex(2);
        using var shadow = passes.GetArrayElementAtIndex(3);
        using var tags = shadow.FindPropertyRelative("m_State.m_Tags.tags");
        bool caster = false;
        for (int i = 0; i < tags.arraySize; i++)
        {
            using var tag = tags.GetArrayElementAtIndex(i);
            using var key = tag.FindPropertyRelative("first");
            using var value = tag.FindPropertyRelative("second");
            if (key.stringValue.Equals("LightMode", System.StringComparison.OrdinalIgnoreCase) &&
                value.stringValue.Equals("ShadowCaster", System.StringComparison.OrdinalIgnoreCase)) caster = true;
        }
        if (!caster) throw new InvalidDataException("Missing ShadowCaster LightMode.");
        if (shadow.FindPropertyRelative("m_State.m_Name").stringValue != "CAST" ||
            shadow.FindPropertyRelative("m_ProgramMask").intValue != 6)
            throw new InvalidDataException("Missing ShadowCaster programs.");
        using var mask = layer.FindPropertyRelative("m_ProgramMask");
        if (mask.intValue != 14) throw new InvalidDataException("Missing geometry stage.");
        using var layerName = layer.FindPropertyRelative("m_State.m_Name");
        using var blend = layer.FindPropertyRelative("m_State.rtBlend0.destBlend.name");
        using var stencil = layer.FindPropertyRelative("m_State.stencilRef.name");
        using var sharedName = shared.FindPropertyRelative("m_UseName");
        using var sharedType = shared.FindPropertyRelative("m_Type");
        using var dependencies = shader.FindProperty("m_Dependencies");
        using var target = new SerializedObject(diffuse);
        using var passName = target.FindProperty("m_ParsedForm.m_SubShaders.Array.data[0].m_Passes.Array.data[0].m_State.m_Name");
        if (layerName.stringValue != "LAYER" || blend.stringValue != "_DstBlend" || stencil.stringValue != "_Ref" ||
            sharedType.intValue != 1 || sharedName.stringValue != diffuse.name + "/BASE" || passName.stringValue != "BASE" ||
            dependencies.arraySize != 1 || dependencies.GetArrayElementAtIndex(0).objectReferenceValue != diffuse)
            throw new InvalidDataException("Missing blend, stencil or UsePass dependency.");
        Debug.Log("HUMANOID_SHADERS_OK");
    }

    static void VerifySkin(SkinnedMeshRenderer skin)
    {
        if (skin.probeAnchor != skin.rootBone || skin.sortingOrder != -7 || skin.allowOcclusionWhenDynamic)
            throw new InvalidDataException("Incorrect renderer probe, sorting or occlusion settings.");
        var mesh = skin.sharedMesh;
        if (!mesh || !mesh.isReadable || mesh.vertexCount != 3 || mesh.subMeshCount != 1 ||
            !mesh.GetIndices(0).SequenceEqual(new[] { 0, 1, 2 }) ||
            !mesh.uv.SequenceEqual(new[] { Vector2.zero, Vector2.right, Vector2.up }))
            throw new InvalidDataException("Unexpected Humanoid triangle or UVs.");
        if (mesh.bindposes.Length != (UnusedBone ? 2 : 1) || mesh.boneWeights.Length != 3 ||
            mesh.boneWeights.Any(weight => weight.boneIndex0 != 0 || weight.weight0 != 1))
            throw new InvalidDataException("Unexpected Humanoid skin weights or bind pose count.");
        if (UnusedBone)
        {
            using var data = new SerializedObject(mesh);
            using var bounds = data.FindProperty("m_BonesAABB");
            using var second = bounds.GetArrayElementAtIndex(1);
            using var min = second.FindPropertyRelative("m_Min");
            using var max = second.FindPropertyRelative("m_Max");
            for (int axis = 0; axis < 3; axis++)
                if (!float.IsPositiveInfinity(min.vector3Value[axis]) || !float.IsNegativeInfinity(max.vector3Value[axis]))
                    throw new InvalidDataException("Incorrect bounds for an unused bone.");
            Debug.Log("ULAC_UNUSED_BONE_OK");
        }
        if (mesh.blendShapeCount != 1 || mesh.GetBlendShapeName(0) != HumanoidSample.ShapeName ||
            mesh.GetBlendShapeFrameCount(0) != 1 || mesh.GetBlendShapeFrameWeight(0, 0) != 100 ||
            skin.GetBlendShapeWeight(0) != 25)
            throw new InvalidDataException("Unexpected Humanoid blend shape or weight.");
        var deltas = new Vector3[mesh.vertexCount];
        mesh.GetBlendShapeFrameVertices(0, 0, deltas, null, null);
        if (!deltas.SequenceEqual(new[] { Vector3.zero, Vector3.zero, new Vector3(0, .125f, 0) }))
            throw new InvalidDataException("Incorrect Humanoid blend shape deltas.");

        var materials = skin.sharedMaterials;
        if (materials.Length != 2 || materials[0] == materials[1] || materials.Any(m => !m || !m.shader) ||
            materials[0].name != "HumanoidTextured" || !materials[0].doubleSidedGI || materials[0].rawRenderQueue != -1 ||
            materials[0].shader.name != "Unilacrum/AvatarDiffuse" ||
            materials[1].shader.name != (HumanoidSample.UseLayers ? "Unilacrum/AvatarLayers" : "Unilacrum/AvatarDiffuse") ||
            ReadColor(materials[0]) != HumanoidSample.FirstColor || ReadColor(materials[1]) != HumanoidSample.SecondColor)
            throw new InvalidDataException("Incorrect Humanoid shader or material slots.");
        var (diffuse, scale, offset) = ReadTexture(materials[0], "_MainTex");
        if (diffuse is not Texture2D image || !image || !image.isReadable || image.width != 2 || image.height != 2 ||
            image.format != TextureFormat.RGBA32 || image.mipmapCount != 1 ||
            image.wrapModeU != TextureWrapMode.Clamp || image.wrapModeV != TextureWrapMode.Repeat ||
            image.wrapModeW != TextureWrapMode.Mirror || image.name != "HumanoidDiffuse" ||
            !image.GetPixels32().SequenceEqual(HumanoidSample.Pixels) ||
            scale != HumanoidSample.TextureScale || offset != HumanoidSample.TextureOffset)
            throw new InvalidDataException("Incorrect Humanoid texture, sampler, or UV transform.");
        if (HumanoidSample.UseLayers) VerifyLayers(materials[1], image, materials[0].shader);
    }

    static void VerifyMonitor(GameObject instance, SkinnedMeshRenderer skin)
    {
        var camera = instance.GetComponentsInChildren<Camera>(true).Single();
        var light = instance.GetComponentsInChildren<Light>(true).Single();
        if (camera.enabled || camera.gameObject.activeSelf || camera.clearFlags != CameraClearFlags.SolidColor ||
            camera.backgroundColor != Color.magenta || camera.rect != new Rect(.25f, .125f, .5f, .75f) ||
            !camera.orthographic || camera.orthographicSize != 1.5f || !Mathf.Approximately(camera.fieldOfView, 42) ||
            camera.cullingMask != 1 << 9 || camera.allowHDR || camera.depth != -3)
            throw new InvalidDataException("Incorrect camera projection or render settings.");
        if (!light.enabled || light.type != LightType.Spot || light.color != Color.cyan ||
            light.intensity != 2.5f || light.range != 6 || light.spotAngle != 56 || light.innerSpotAngle != 21 ||
            light.shadows != LightShadows.Hard || light.shadowStrength != .75f || light.cullingMask != 1 << 11 ||
            light.cookie != ReadTexture(skin.sharedMaterial, "_MainTex").Image)
            throw new InvalidDataException("Incorrect spot light, shadow or cookie.");
        var target = camera.targetTexture;
        if (!target || target.width != 128 || target.height != 64 || target.filterMode != FilterMode.Point ||
            target.wrapMode != TextureWrapMode.Clamp || !target.useMipMap || target.autoGenerateMips)
            throw new InvalidDataException("Incorrect camera target or sampler.");
        if (HumanoidSample.UseLayers)
        {
            var binding = ReadTexture(skin.sharedMaterials[1], "_Monitor");
            if (binding.Image != target || binding.Scale != HumanoidSample.TextureScale ||
                binding.Offset != HumanoidSample.TextureOffset)
                throw new InvalidDataException("Camera and material did not share a render target with the expected UVs.");
        }
        Debug.Log("HUMANOID_MONITOR_OK");
    }

    public static async void Run()
    {
        try
        {
            await Verify();
            EditorApplication.Exit(0);
        }
        catch (System.Exception error)
        {
            Debug.LogException(error);
            EditorApplication.Exit(1);
        }
    }

    static void VerifySerializedSettings(VRCAvatarDescriptor descriptor, SkinnedMeshRenderer skin)
    {
        using var data = new SerializedObject(descriptor);
        SerializedProperty Property(string path) => data.FindProperty(path) ??
            throw new InvalidDataException("Missing descriptor property " + path);
        string sdk = UnityEditor.PackageManager.PackageInfo.FindForAssetPath("Packages/com.vrchat.avatars/package.json").version;
        if (Property("unityVersion").stringValue != Application.unityVersion || Property("sdkVersion").stringValue != sdk)
            throw new InvalidDataException("Incorrect captured Editor or SDK version.");
        const string eyes = "customEyeLookSettings.";
        if (Property("ScaleIPD").boolValue ||
            Property("portraitCameraPositionOffset").vector3Value != new Vector3(.125f, -.25f, .5f) ||
            Property(eyes + "eyeMovement.confidence").floatValue != .25f ||
            Property(eyes + "eyesLookingUp.linked").boolValue ||
            Property(eyes + "leftEye").objectReferenceValue != descriptor.GetComponentsInChildren<Transform>().Single(t => t.name == "Head") ||
            Property(eyes + "eyelidsSkinnedMesh").objectReferenceValue != skin)
            throw new InvalidDataException("Incorrect portrait or eye look configuration.");
        const string set = "faceTrackingBlendshapesSetList.Array.data[0].";
        const string input = "faceTrackingParameterBehaviors.Array.data[0].";
        if (Property("faceTrackingMeshes.Array.data[0]").objectReferenceValue != skin ||
            Property(set + "setName").stringValue != "Smile" ||
            Property(set + "faceTrackingBlendshapeMultipliers.Array.data[0]").floatValue != .875f ||
            !Property(input + "inputInverted.Array.data[0]").boolValue ||
            Property(input + "combineMode").intValue != 1 || Property("visemeDampenAmount").floatValue != .625f)
            throw new InvalidDataException("Incorrect face tracking configuration.");
        using var bone = new SerializedObject(descriptor.GetComponentInChildren<VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone>(true));
        if (bone.FindProperty("foldout_forces").boolValue || !bone.FindProperty("foldout_gizmos").boolValue ||
            bone.FindProperty("boneOpacity").floatValue != .375f || bone.FindProperty("limitOpacity").floatValue != .625f)
            throw new InvalidDataException("Incorrect PhysBone display settings.");
        Debug.Log("HUMANOID_SERIALIZED_SETTINGS_OK");
    }

    static async Task Verify()
    {
        var bundle = AssetBundle.LoadFromFile("UnilacrumAvatarDirect.vrca");
        if (!bundle) throw new InvalidDataException("Cannot load the generated Humanoid sample.");
        try
        {
            var path = bundle.GetAllAssetNames().Single();
            if (!Regex.IsMatch(path, @"^assets/prefab-id-v1_avtr_[0-9a-f-]{36}_[0-9]{10}\.prefab$") ||
                bundle.name != Path.GetFileName(path) + ".unity3d" || bundle.isStreamedSceneAssetBundle ||
                !bundle.Contains(Path.GetFileNameWithoutExtension(path)))
                throw new InvalidDataException("Unexpected Humanoid Local Test container.");
            var root = bundle.LoadAsset<GameObject>(path);
            if (!root || !root.activeSelf || root.name != Path.GetFileNameWithoutExtension(path) ||
                !root.GetComponent<VRC.SDK3.VRCTestMarker>() || !root.TryGetComponent<VRC.Core.PipelineManager>(out var pipeline))
                throw new InvalidDataException("Missing active Humanoid prefab or Local Test components.");
            if (string.IsNullOrEmpty(pipeline.blueprintId) ||
                !root.name.StartsWith("prefab-id-v1_" + pipeline.blueprintId + "_", System.StringComparison.Ordinal))
                throw new InvalidDataException("Local Test prefab and captured PipelineManager have different IDs.");

            var animator = root.GetComponent<Animator>();
            if (!root.GetComponents<Component>().Take(4).Select(c => c.GetType()).SequenceEqual(new[] {
                typeof(Transform), typeof(VRC.Core.PipelineManager), typeof(Animator), typeof(VRCAvatarDescriptor) }))
                throw new InvalidDataException("Different root component order.");
            if (!animator || !animator.enabled || !animator.avatar || !animator.avatar.isValid || !animator.isHuman ||
                !animator.keepAnimatorStateOnDisable)
                throw new InvalidDataException("Expected a valid and active Humanoid Animator.");
            var skin = root.GetComponentsInChildren<SkinnedMeshRenderer>().Single();
            var descriptor = root.GetComponent<VRCAvatarDescriptor>();
            if (!skin.enabled || !descriptor || !descriptor.enabled || descriptor.ViewPosition != HumanoidSample.ViewPosition ||
                descriptor.lipSync != VRC_AvatarDescriptor.LipSyncStyle.VisemeBlendShape || descriptor.VisemeSkinnedMesh != skin ||
                descriptor.VisemeBlendShapes == null || descriptor.VisemeBlendShapes.Length != HumanoidSample.VisemeCount ||
                descriptor.VisemeBlendShapes.Any(shape => shape != HumanoidSample.ShapeName))
                throw new InvalidDataException("Incorrect Humanoid descriptor or viseme renderer.");
            VerifySerializedSettings(descriptor, skin);
            var layers = descriptor.baseAnimationLayers;
            var special = descriptor.specialAnimationLayers;
            if (layers == null || special == null ||
                !layers.Select(l => (int)l.type).SequenceEqual(new[] { 0, 2, 3, 4, 5 }) ||
                !special.Select(l => (int)l.type).SequenceEqual(new[] { 6, 7, 8 }) ||
                layers.Concat(special).Where(l => (int)l.type != 5 && (int)l.type != 0).Any(l => !l.isDefault || l.animatorController != null || l.mask != null))
                throw new InvalidDataException("Incorrect Humanoid default playable layers.");

            await VerifyContents(root);
            Debug.Log("HUMANOID_DIRECT_OK " + path);
        }
        finally { bundle.Unload(true); }
    }

    internal static async Task VerifyContents(GameObject root)
    {
        VerifySkin(root.GetComponentInChildren<SkinnedMeshRenderer>(true));
        var instance = Object.Instantiate(root);
        try
        {
            var liveAnimator = instance.GetComponent<Animator>();
            var hips = liveAnimator.GetBoneTransform(HumanBodyBones.Hips);
            var head = liveAnimator.GetBoneTransform(HumanBodyBones.Head);
            var leftHand = liveAnimator.GetBoneTransform(HumanBodyBones.LeftHand);
            var rightHand = liveAnimator.GetBoneTransform(HumanBodyBones.RightHand);
            if (!hips || hips.name != "Hips" || !head || head.name != "Head" ||
                !leftHand || leftHand.name != "LeftHand" || !rightHand || rightHand.name != "RightHand" ||
                !head.IsChildOf(hips) || !leftHand.IsChildOf(hips) || !rightHand.IsChildOf(hips))
                throw new InvalidDataException("Incorrect instantiated Humanoid bone mapping.");
            DynamicsSample.Verify(instance, hips, head);
            await AudioSample.Verify(instance);
            var liveSkin = instance.GetComponentsInChildren<SkinnedMeshRenderer>().Single();
            VerifyMonitor(instance, liveSkin);
            ParticleSample.Verify(instance, liveSkin);
            PlaybackSample.Verify(instance);
            ControllerSample.Verify(instance);
            if (liveSkin.rootBone != hips || !liveSkin.bones.SequenceEqual(UnusedBone ? new[] { hips, head } : new[] { hips }))
                throw new InvalidDataException("Unexpected bone mapping on the instantiated Humanoid skin.");
        }
        finally { Object.DestroyImmediate(instance); }
    }
}
