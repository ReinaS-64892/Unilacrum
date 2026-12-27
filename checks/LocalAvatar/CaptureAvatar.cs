// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3A.Editor;
using VRC.SDKBase.Editor.BuildPipeline;

// Install in Assets/Editor of a disposable project only.
public sealed class CaptureAvatar : AssetPostprocessor, IVRCSDKPreprocessAvatarCallback
{
    public int callbackOrder => int.MaxValue;
    static AvatarCapture capture;

    static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] from) =>
        capture?.OnAssetsImported(imported);

    const string PendingBuild = "Unilacrum.LocalTest.PendingBuild";

    public static void Run()
    {
        SessionState.SetBool(PendingBuild, true);
        Resume();
    }

    // A newly imported SDK project can switch API compatibility levels during
    // startup. Keep the request through that assembly reload, but never replay
    // a build that already started.
    [InitializeOnLoadMethod]
    static void Resume()
    {
        if (!SessionState.GetBool(PendingBuild, false)) return;
        EditorApplication.update -= StartWhenReady;
        EditorApplication.update += StartWhenReady;
    }

    static void StartWhenReady()
    {
        if (EditorApplication.isCompiling || EditorApplication.isUpdating) return;
        EditorApplication.update -= StartWhenReady;
        SessionState.EraseBool(PendingBuild);
        Build();
    }

    static async void Build()
    {
        try
        {
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64 ||
                File.Exists("pending.ulac") || File.Exists("built.ulac"))
                throw new InvalidOperationException("Expected a fresh Win64 build directory.");
            Debug.Log("ULAC_BUILD_START");
            string prefab = Environment.GetEnvironmentVariable("ULAC_PREFAB");
            string source = Environment.GetEnvironmentVariable("ULAC_SCENE");
            if (string.IsNullOrEmpty(prefab) == string.IsNullOrEmpty(source))
                throw new InvalidOperationException("Specify exactly one of ULAC_SCENE and ULAC_PREFAB.");
            var scene = string.IsNullOrEmpty(prefab) ? EditorSceneManager.OpenScene(source) :
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            if (!string.IsNullOrEmpty(prefab))
            {
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(prefab);
                if (!asset || !prefab.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Expected a prefab asset.");
                PrefabUtility.InstantiatePrefab(asset, scene);
            }
            var root = scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<VRCAvatarDescriptor>())
                .Single().gameObject;
            // An absent build-time component can disappear during preprocessing
            // along with all the animation clips it would have generated.
            int missing = root.GetComponentsInChildren<Transform>(true)
                .Sum(t => GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject));
            if (missing != 0)
                Debug.LogWarning($"ULAC_MISSING_SCRIPTS count={missing}. Check the avatar's packages before comparing generated layers.");
            EditorWindow.GetWindow<VRCSdkControlPanel>();
            if (!VRCSdkControlPanel.TryGetBuilder<IVRCSdkAvatarBuilderApi>(out var builder))
                throw new InvalidOperationException("No avatar builder.");
            capture = new AvatarCapture();
            await builder.BuildAndTest(root);
            await capture.Save("pending.ulac");
            File.Move("pending.ulac", "built.ulac");
            Debug.Log("ULAC_CAPTURE_OK");
            EditorApplication.Exit(0);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(1);
        }
        finally { capture = null; }
    }

    public bool OnPreprocessAvatar(GameObject root)
    {
        if (capture == null) return true;
        try
        {
            capture.Capture(root, Environment.GetEnvironmentVariable("ULAC_SHADER_PROFILE"), "Assets/AvatarParticles.shader");
            return true;
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            return false;
        }
    }
}
