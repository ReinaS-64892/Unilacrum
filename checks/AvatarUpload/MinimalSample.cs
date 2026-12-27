// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using VRC.Core;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3A.Editor;
using VRC.SDKBase.Editor;
using Unilacrum.VRChat;
using AvatarBuilder = Unilacrum.VRChat.AvatarBuilder;

// Only the root and three components. No mesh, rig, or project asset.
internal static class MinimalSample
{
    internal static bool Enabled => Environment.GetEnvironmentVariable("ULAC_TEST_MINIMAL") == "1";

    static async Task<ScriptFields> Read(string path, string id, Type[] components)
    {
        var bundle = AssetBundle.LoadFromFile(path);
        if (!bundle) throw new InvalidDataException("Cannot load minimal fixture.");
        try
        {
            var root = bundle.LoadAsset<GameObject>(bundle.GetAllAssetNames().Single());
            if (!root || root.transform.childCount != 0 || root.GetComponent<Animator>().avatar ||
                !root.GetComponents<Component>().Select(c => c.GetType()).SequenceEqual(components) ||
                !AvatarBuilder.Matches(root.GetComponent<PipelineManager>(), id))
                throw new InvalidDataException("Unexpected minimal avatar components or blueprint.");
            return new ScriptFields(root);
        }
        finally { await bundle.UnloadAsync(true); }
    }

    internal static async Task Run(AvatarOutput output, bool offline, IAvatarService service)
    {
        if (!Application.isBatchMode) throw new InvalidOperationException("Run with verify.sh --minimal.");
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
        var root = new GameObject("Minimal");
        root.AddComponent<Animator>();
        root.AddComponent<VRCAvatarDescriptor>();
        if (!root.TryGetComponent<PipelineManager>(out var manager)) manager = root.AddComponent<PipelineManager>();
        manager.blueprintId = "";
        if (!AvatarBuilder.IsMinimal(root) || !EditorSceneManager.SaveScene(scene, "Assets/Minimal.unity"))
            throw new InvalidDataException("Invalid single-object fixture.");
        var components = root.GetComponents<Component>().Select(c => c.GetType()).ToArray();
        Selection.activeGameObject = root;
        if (offline)
        {
            if (!EditorApplication.ExecuteMenuItem("Tools/Unilacrum/Build and Upload Selected Avatar..."))
                throw new InvalidDataException("Missing build menu.");
            var window = EditorWindow.GetWindow<AvatarUploadWindow>();
            window.Output = output;
            if (!await window.StartBuild(false) || !string.IsNullOrEmpty(manager.blueprintId))
                throw new InvalidDataException("Minimal check-only failed or assigned an ID.");
            window.Close();
            return;
        }
        EditorWindow.GetWindow<VRCSdkControlPanel>();
        if (!VRCSdkControlPanel.TryGetBuilder<IVRCSdkAvatarBuilderApi>(out var builder))
            throw new InvalidOperationException("Missing SDK builder.");
        var publication = await AvatarPublication.Open(root, "", service, "Fixture", "", default);
        string id = publication.Blueprint, built = null;
        void Success(object sender, string path) => built = path;
        builder.OnSdkBuildSuccess += Success;
        try
        {
            await AvatarBuilder.BuildAndVerify(root, id, Debug.Log, async file =>
            {
                if (!File.Exists(built) || Path.GetFullPath(built) == Path.GetFullPath(file.BundlePath))
                    throw new InvalidDataException("Missing independent SDK output.");
                var sdk = await Read(built, id, components);
                string folder = Path.GetDirectoryName(file.BundlePath);
                string writer = output == AvatarOutput.Writer ? file.BundlePath : Path.Combine(folder, "writer.vrca");
                var fields = await Read(writer, id, components);
                await CompareBuild.CheckBundleBytes(built, writer);
                if (sdk.Differences(fields).Length != 0 || output != AvatarOutput.Writer &&
                    fields.Differences(await Read(file.BundlePath, id, components)).Length != 0)
                    throw new InvalidDataException("Minimal avatar script fields changed.");
                Debug.Log($"ULAC_MINIMAL_COMPARE components={components.Length} scripts={fields.Count}");
                string image = Path.Combine(folder, "thumbnail.png");
                File.WriteAllText(image, "fixture");
                await publication.Send(file, image, (_, size) => size > 0, null, default);
            }, default, output);
        }
        finally { builder.OnSdkBuildSuccess -= Success; }
        if (Directory.EnumerateFiles("Assets", "*.ulacverify*").Any() || AvatarBuilder.Busy)
            throw new InvalidDataException("Minimal build did not clean up.");
    }
}
