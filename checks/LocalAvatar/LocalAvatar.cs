// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Unilacrum;
using Unilacrum.Unity;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3A.Editor;

public static class LocalAvatar
{
    // The SDK saves a prefab. Its references must survive a scene reload.
    static void PersistResources(GameObject root)
    {
        void Save(UnityEngine.Object asset)
        {
            if (asset && !AssetDatabase.Contains(asset))
                AssetDatabase.CreateAsset(asset, AssetDatabase.GenerateUniqueAssetPath("Assets/Resource.asset"));
        }
        Save(root.GetComponent<Animator>().avatar);
        foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true)) Save(filter.sharedMesh);
        foreach (var r in root.GetComponentsInChildren<Renderer>(true))
        {
            if (r is SkinnedMeshRenderer skin) Save(skin.sharedMesh);
            foreach (var mat in r.sharedMaterials)
            {
                if (!mat) throw new InvalidDataException("Missing material.");
                foreach (var property in mat.GetTexturePropertyNames()) Save(mat.GetTexture(property));
                Save(mat);
            }
        }
        AssetDatabase.SaveAssets();
    }

    // Only load the sample built in this invocation, never an arbitrary input bundle.
    static void VerifySample(string path)
    {
        var bundle = AssetBundle.LoadFromFile(path);
        if (!bundle) throw new InvalidDataException("Cannot load the generated avatar.");
        try
        {
            var prefab = bundle.LoadAllAssets<GameObject>().Single();
            var descriptor = prefab.GetComponent<VRCAvatarDescriptor>();
            var animator = prefab.GetComponent<Animator>();
            var mesh = prefab.GetComponentInChildren<MeshFilter>()?.sharedMesh;
            var mat = prefab.GetComponentInChildren<MeshRenderer>()?.sharedMaterial;
            if (!descriptor || descriptor.ViewPosition != new Vector3(0, 1.4f, .2f) ||
                !animator || !animator.avatar || !animator.avatar.isValid || animator.isHuman ||
                !mesh || mesh.vertexCount != 6 || mesh.GetIndexCount(0) != 24 || !mat ||
                !prefab.GetComponent<VRC.Core.PipelineManager>())
                throw new InvalidDataException("Unexpected contents in the generated sample.");
            Debug.Log("UNILACRUM_BEACON_VERIFIED " + prefab.name);
        }
        finally { bundle.Unload(true); }
    }

    public static async void Run()
    {
        try
        {
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64)
                throw new InvalidOperationException("Expected Win64.");
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            if (Environment.GetEnvironmentVariable("ULAC_SAMPLE") == "1") BeaconSample.Write("avatar.ulac");
            using var stream = File.OpenRead("avatar.ulac");
            var scene = ScenePackage.Read(stream);
            if (scene.Animations.Count != 0)
                throw new NotSupportedException("Animation clips require a controller.");
            var textured = scene.Materials.Values.Any(m => m.Textures.Count != 0);
            var instance = UnityScene.Export(scene, null, textured ? Shader.Find("Standard") : null);
            var root = instance.Roots.Single();
            var animator = root.GetComponent<Animator>();
            if (!animator || !animator.avatar || !animator.avatar.isValid)
                throw new InvalidDataException("Expected a valid avatar on the root.");
            if (!root.activeSelf || !root.GetComponentsInChildren<Renderer>().Any(r => r.enabled))
                throw new InvalidDataException("Expected an active avatar with a renderer.");
            PersistResources(root);
            root.AddComponent<VRC.Core.PipelineManager>();
            var descriptor = root.AddComponent<VRCAvatarDescriptor>();
            descriptor.ViewPosition = new Vector3(0, 1.4f, .2f);
            await System.Threading.Tasks.Task.Delay(2000);
            EditorWindow.GetWindow<VRCSdkControlPanel>();
            if (!VRCSdkControlPanel.TryGetBuilder<IVRCSdkAvatarBuilderApi>(out var builder))
                throw new InvalidOperationException("No avatar builder.");
            Debug.Log("Building " + root.name);
            await builder.BuildAndTest(root);
            var path = Directory.GetFiles(Path.Combine(Environment.GetEnvironmentVariable("XDG_DATA_HOME"), "VRChat", "VRChat", "Avatars"), "*.vrca").Single();
            if (new FileInfo(path).Length == 0) throw new IOException("Empty build.");
            if (Environment.GetEnvironmentVariable("ULAC_SAMPLE") == "1") VerifySample(path);
            File.Copy(path, "avatar.vrca");
            Debug.Log("UNILACRUM_LOCAL_OK " + path);
            EditorApplication.Exit(0);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(1);
        }
    }
}
