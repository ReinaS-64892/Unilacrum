// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
#if UNITY_EDITOR && ULAC_VRC_BASE && ULAC_VRC_AVATARS
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using VRC.Core;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3A.Editor;
using VRC.SDKBase.Editor;
using VRC.SDKBase.Editor.BuildPipeline;

namespace Unilacrum.VRChat
{
    internal static class AvatarBuilder
    {
        public static bool Busy { get; private set; }

        static bool IsSceneAvatar(GameObject root) =>
            root && !EditorUtility.IsPersistent(root) && root.scene.isLoaded && !EditorSceneManager.IsPreviewSceneObject(root) &&
            root.activeInHierarchy && root.TryGetComponent<VRCAvatarDescriptor>(out var descriptor) && descriptor.enabled;

        public static GameObject Selected() =>
            Selection.objects.Length == 1 && Selection.activeObject is GameObject root && IsSceneAvatar(root) ? root : null;

        // Never infer this diagnostic case from an output missing its mesh
        // and rig. Both the selection and the processed clone must match.
        internal static bool IsMinimal(GameObject root) =>
            root && root.transform.childCount == 0 && root.GetComponents<Component>().Length == 4 &&
            root.TryGetComponent<Animator>(out var animator) && !animator.avatar &&
            root.GetComponent<VRCAvatarDescriptor>() && root.GetComponent<PipelineManager>();

        // A new component may have a null string before the SDK clones it.
        internal static bool Matches(PipelineManager manager, string blueprint) =>
            manager && (manager.blueprintId ?? "") == (blueprint ?? "");

        public static void CheckScene(GameObject root)
        {
            if (Application.unityVersion != "6000.0.67f1" ||
                EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64 ||
                !BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, BuildTarget.StandaloneWindows64))
                throw new InvalidOperationException("Unity 6000.0.67f1 と Windows Build Support を使用し、ビルド先を Windows x64 にしてください。");
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("再生モードを終了してからビルドしてください。");
            if (!IsSceneAvatar(root))
                throw new InvalidOperationException("選択したアバターがシーンにないか、無効になっています。");
        }

        public static void CheckTarget(GameObject root, string blueprint)
        {
            CheckScene(root);
            if (!Matches(root.GetComponent<PipelineManager>(), blueprint))
                throw new InvalidOperationException("選択したアバターの Blueprint ID が変わりました。");
        }

        static async Task WaitForEditor(CancellationToken cancel)
        {
            // An SDK build can finish while an automatic asset refresh is still running.
            while (EditorApplication.isCompiling || EditorApplication.isUpdating)
                await Task.Delay(100, cancel);
            cancel.ThrowIfCancellationRequested();
        }

        public static async Task BuildAndVerify(GameObject root, string blueprint, Action<string> report,
            Func<BuildWorkspace.VerifiedAvatar, Task> onVerified, CancellationToken cancel,
            AvatarOutput output = AvatarOutput.Writer)
        {
            if (Busy) throw new InvalidOperationException("An Unilacrum build is already running.");
            CheckTarget(root, blueprint);
            // Anonymous verification never has an upload continuation. Leave
            // the scene's pipeline ID intact and only name the disposable bundle.
            bool anonymous = onVerified == null && string.IsNullOrEmpty(blueprint);
            string destination = anonymous ? $"avtr_{Guid.NewGuid():D}" : blueprint;
            AvatarPublication.ValidateId(destination);
            Busy = true;
            try
            {
                bool minimal = IsMinimal(root);
                using var job = new BuildWorkspace(minimal);
                report("Unilacrum のビルドツールを準備しています。");
                var capture = await job.Prepare(cancel);
                await WaitForEditor(cancel);
                CheckTarget(root, blueprint);
                report("VRChat SDK でビルドし、前処理後のアバターをキャプチャしています。");
                EditorWindow.GetWindow<VRCSdkControlPanel>();
                if (!VRCSdkControlPanel.TryGetBuilder<IVRCSdkAvatarBuilderApi>(out var sdk) ||
                    sdk.BuildState == SdkBuildState.Building || sdk.UploadState == SdkUploadState.Uploading)
                    throw new InvalidOperationException("Open the VRChat SDK panel and wait for an idle avatar builder.");
                using var rebuild = output == AvatarOutput.Writer ? null : new AvatarRebuild(output, root);
                await AvatarBuildCallback.Build(sdk, root, blueprint, capture, rebuild, minimal);
                await WaitForEditor(cancel);
                CheckTarget(root, blueprint);
                report("キャプチャした抽象表現を保存しています。");
                await capture.Save(job.Scene);
                report("Unilacrum で AssetBundle を生成しています。");
                await job.Write(destination, anonymous, cancel);
                if (rebuild != null)
                {
                    await WaitForEditor(cancel);
                    CheckTarget(root, blueprint);
                    report("Unilacrum の出力を読み込み、Unity で AssetBundle を再ビルドしています。");
                    await job.Rebuild(rebuild, destination, anonymous, cancel);
                    await WaitForEditor(cancel);
                    CheckTarget(root, blueprint);
                }
                report("別の Unity Editor で Prefab を読み込んで検査しています。起動には数分かかる場合があります。");
                BuildWorkspace.VerifiedAvatar bundle = null;
                if (anonymous) await job.VerifyAnonymous(destination, cancel);
                else bundle = await job.Verify(destination, cancel);
                await WaitForEditor(cancel);
                CheckTarget(root, blueprint);
                if (onVerified != null) await onVerified(bundle);
            }
            finally { Busy = false; }
        }
    }

    // Only armed between the SDK's start event for our target and completion of
    // its Build task. Unrelated SDK builds run without any capture or upload.
    public sealed class AvatarBuildCallback : AssetPostprocessor, IVRCSDKPreprocessAvatarCallback
    {
        public int callbackOrder => int.MaxValue;
        static Func<GameObject, bool> active;
        static IAvatarCapture processed;
        public bool OnPreprocessAvatar(GameObject avatar) => active?.Invoke(avatar) ?? true;

        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] from) =>
            processed?.OnAssetsImported(imported);

        internal static async Task Build(IVRCSdkAvatarBuilderApi sdk, GameObject target, string blueprint,
            IAvatarCapture capture, AvatarRebuild rebuild, bool minimal)
        {
            bool started = false, captured = false;
            Exception failure = null;
            bool OnClone(GameObject clone)
            {
                try
                {
                    if (captured || failure != null || !AvatarBuilder.Matches(clone.GetComponent<PipelineManager>(), blueprint) ||
                        clone.GetComponent<VRC.SDK3.VRCTestMarker>())
                        throw new InvalidDataException("Unexpected SDK build target or duplicate avatar callback.");
                    if (minimal != AvatarBuilder.IsMinimal(clone) || minimal != AvatarBuilder.IsMinimal(target))
                        throw new InvalidDataException("SDK のビルド中にアバターの最小構成が変わりました。");
                    capture.Capture(clone, minimal);
                    rebuild?.Capture(clone);
                    captured = true;
                    processed = capture;
                    return true;
                }
                catch (Exception e)
                {
                    failure = e;
                    processed = null;
                    return false;
                }
            }
            void Start(object sender, object obj)
            {
                if (started || obj as GameObject != target)
                {
                    failure = new InvalidOperationException("Unexpected SDK build during avatar capture.");
                    active = null;
                    processed = null;
                    return;
                }
                started = true;
                active = OnClone;
            }

            sdk.OnSdkBuildStart += Start;
            try
            {
                // The returned SDK bundle is never opened, replaced or uploaded.
                string sdkOutput = await sdk.Build(target);
                if (failure != null || !captured || string.IsNullOrEmpty(sdkOutput) || !File.Exists(sdkOutput))
                    throw new InvalidDataException("The SDK did not finish a captured avatar build.");
            }
            catch (Exception) when (failure != null)
            {
                throw new InvalidOperationException("Avatar capture failed.", failure);
            }
            finally
            {
                active = null;
                processed = null;
                sdk.OnSdkBuildStart -= Start;
            }
        }
    }
}
#endif
