// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3A.Editor;
using VRC.SDKBase.Editor;
using VRC.SDKBase.Editor.BuildPipeline;
using Object = UnityEngine.Object;

// Exercise both lifetimes found in SDK preprocessors, including a controller
// that has a valid path during capture but has vanished by the rebuild.
public sealed class GeneratedSample : IVRCSDKPreprocessAvatarCallback
{
    const string BasePath = "Assets/GeneratedBase.controller";
    const string FxPath = "Assets/GeneratedFX.controller";
    public int callbackOrder => int.MaxValue - 2;
    internal static bool Enabled => Environment.GetEnvironmentVariable("ULAC_TEST_GENERATED") == "1";
    internal static bool Released { get; private set; }

    public static void CheckTexture()
    {
        var image = new Texture2D(16, 8, TextureFormat.RGBA32, true, true) {
            filterMode = FilterMode.Point, wrapModeU = TextureWrapMode.Mirror, wrapModeV = TextureWrapMode.Clamp
        };
        Texture2D copy = null;
        try
        {
            image.Apply(true, true);
            copy = (Texture2D)Unilacrum.VRChat.AvatarRebuild.Duplicate(image);
            if (copy == image || image.isReadable || copy.isReadable || copy.width != 16 || copy.height != 8 ||
                copy.mipmapCount != 5 || copy.filterMode != image.filterMode || copy.wrapModeU != image.wrapModeU ||
                copy.wrapModeV != image.wrapModeV || copy.isDataSRGB != image.isDataSRGB || copy.format != image.format)
                throw new InvalidDataException("Non-readable texture changed when staged.");
        }
        finally
        {
            if (copy) Object.DestroyImmediate(copy);
            Object.DestroyImmediate(image);
        }
    }

    public bool OnPreprocessAvatar(GameObject clone)
    {
        if (!Enabled) return true;
        if (!Application.isBatchMode || !VRCSdkControlPanel.TryGetBuilder<IVRCSdkAvatarBuilderApi>(out var builder))
            throw new InvalidOperationException("Expected a disposable SDK project.");

        AnimatorController Temporary(RuntimeAnimatorController source, string path)
        {
            if (File.Exists(path) || File.Exists(path + ".meta") ||
                !AssetDatabase.CopyAsset(AssetDatabase.GetAssetPath(source), path))
                throw new IOException("Failed to create a fixture controller.");
            return AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
        }

        var generated = new List<Object>();
        T Copy<T>(T asset) where T : Object
        {
            var copy = Object.Instantiate(asset);
            generated.Add(copy);
            copy.name = asset.name;
            return copy;
        }

        var descriptor = clone.GetComponent<VRCAvatarDescriptor>();
        var menu = descriptor.expressionsMenu = Copy(descriptor.expressionsMenu);
        menu.controls[0].subMenu = Copy(menu.controls[0].subMenu);
        descriptor.expressionParameters = Copy(descriptor.expressionParameters);
        var controller = new AnimatorController();
        generated.Add(controller);
        var graph = Temporary(descriptor.baseAnimationLayers[0].animatorController, BasePath);
        EditorUtility.CopySerialized(graph, controller);
        descriptor.baseAnimationLayers[0].animatorController = controller;
        descriptor.baseAnimationLayers[0].mask = Copy(descriptor.baseAnimationLayers[0].mask);

        var skin = descriptor.VisemeSkinnedMesh;
        var mesh = Copy(skin.sharedMesh);
        var weights = mesh.boneWeights;
        var head = clone.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
        mesh.bindposes = new[] { mesh.bindposes[0], head.worldToLocalMatrix * skin.transform.localToWorldMatrix };
        mesh.boneWeights = weights; // No vertex uses the second bone.
        skin.bones = new[] { skin.bones[0], head };
        foreach (var particles in clone.GetComponentsInChildren<ParticleSystemRenderer>(true))
            if (particles.mesh == skin.sharedMesh) particles.mesh = mesh;
        skin.sharedMesh = mesh;

        var normal = skin.sharedMaterial;
        var alternate = AssetDatabase.LoadAssetAtPath<Material>("Assets/Alternate.mat");
        var first = skin.sharedMaterial = Copy(normal);
        var swap = Copy(alternate);
        int index = Array.FindIndex(descriptor.baseAnimationLayers, l => (int)l.type == 5);
        var transient = Temporary(descriptor.baseAnimationLayers[index].animatorController, FxPath);
        descriptor.baseAnimationLayers[index].animatorController = transient;
        foreach (var child in transient.layers[0].stateMachine.states)
        {
            var clip = Copy((AnimationClip)child.state.motion);
            clip.name = "Generated"; // Deliberately ambiguous, distinct material curves.
            child.state.motion = clip;
            foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
            {
                var keys = AnimationUtility.GetObjectReferenceCurve(clip, binding);
                for (int i = 0; i < keys.Length; ++i)
                {
                    if (keys[i].value == normal) keys[i].value = first;
                    if (keys[i].value == alternate) keys[i].value = swap;
                }
                AnimationUtility.SetObjectReferenceCurve(clip, binding, keys);
            }
        }

        if (generated.Any(EditorUtility.IsPersistent) || !EditorUtility.IsPersistent(transient))
            throw new InvalidOperationException("Unexpected preprocessor asset lifetime.");
        void Release(object sender, string _)
        {
            builder.OnSdkBuildSuccess -= Release;
            foreach (var obj in generated)
                if (obj && !EditorUtility.IsPersistent(obj)) Object.DestroyImmediate(obj);
            bool removedBase = AssetDatabase.DeleteAsset(BasePath);
            bool removedFx = AssetDatabase.DeleteAsset(FxPath);
            Released = removedBase && removedFx && !generated.Any(o => o) && !graph && !transient;
            if (Released) Debug.Log("ULAC_GENERATED_RELEASED");
        }
        builder.OnSdkBuildSuccess += Release;
        return true;
    }
}
