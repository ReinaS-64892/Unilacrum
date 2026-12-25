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

        public static GameObject Selected()
        {
            if (Selection.objects.Length != 1) return null;
            var root = Selection.activeGameObject;
            if (!root || EditorUtility.IsPersistent(root) || !root.scene.isLoaded || EditorSceneManager.IsPreviewSceneObject(root) ||
                !root.activeInHierarchy || !root.GetComponent<VRCAvatarDescriptor>()) return null;
            return root;
        }

        public static void CheckTarget(GameObject root, string blueprint)
        {
            if (Application.unityVersion != "6000.0.67f1" ||
                EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64)
                throw new InvalidOperationException("Use Unity 6000.0.67f1 with the Windows x64 build target.");
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Leave Play mode before building an avatar.");
            if (!root || !root.scene.isLoaded || !root.activeInHierarchy || EditorUtility.IsPersistent(root) ||
                EditorSceneManager.IsPreviewSceneObject(root) ||
                !root.TryGetComponent<PipelineManager>(out var manager) ||
                !root.GetComponent<VRCAvatarDescriptor>() || manager.blueprintId != blueprint)
                throw new InvalidOperationException("The selected avatar or its blueprint changed.");
        }

        static async Task WaitForEditor(CancellationToken cancel)
        {
            // An SDK build can finish while an automatic asset refresh is still running.
            while (EditorApplication.isCompiling || EditorApplication.isUpdating)
                await Task.Delay(100, cancel);
            cancel.ThrowIfCancellationRequested();
        }

        public static async Task BuildAndVerify(GameObject root, string blueprint, Action<string> report,
            Func<BuildWorkspace.VerifiedAvatar, Task> onVerified, CancellationToken cancel)
        {
            if (Busy) throw new InvalidOperationException("An Unilacrum build is already running.");
            CheckTarget(root, blueprint);
            // Anonymous verification never has an upload continuation. Leave
            // the scene's pipeline ID intact and only name the disposable bundle.
            string destination = onVerified == null && string.IsNullOrEmpty(blueprint)
                ? $"avtr_{Guid.NewGuid():D}" : blueprint;
            AvatarPublication.ValidateId(destination);
            Busy = true;
            try
            {
                using var job = new BuildWorkspace();
                report("Preparing Unilacrum tools");
                var capture = await job.Prepare(cancel);
                await WaitForEditor(cancel);
                CheckTarget(root, blueprint);
                report("Building with the VRChat SDK and capturing the processed avatar");
                EditorWindow.GetWindow<VRCSdkControlPanel>();
                if (!VRCSdkControlPanel.TryGetBuilder<IVRCSdkAvatarBuilderApi>(out var sdk) ||
                    sdk.BuildState == SdkBuildState.Building || sdk.UploadState == SdkUploadState.Uploading)
                    throw new InvalidOperationException("Open the VRChat SDK panel and wait for an idle avatar builder.");
                await AvatarBuildCallback.Build(sdk, root, blueprint, capture);
                await WaitForEditor(cancel);
                CheckTarget(root, blueprint);
                report("Saving the captured avatar");
                await capture.Save(job.Scene);
                report("Writing the Unilacrum AssetBundle");
                await job.Write(destination, cancel);
                report("Checking the generated prefab in an isolated Unity Editor");
                var bundle = await job.Verify(destination, cancel);
                await WaitForEditor(cancel);
                CheckTarget(root, blueprint);
                if (onVerified != null) await onVerified(bundle);
            }
            finally { Busy = false; }
        }
    }

    // Only armed between the SDK's start event for our target and completion of
    // its Build task. Unrelated SDK builds run without any capture or upload.
    public sealed class AvatarBuildCallback : IVRCSDKPreprocessAvatarCallback
    {
        public int callbackOrder => int.MaxValue;
        static Func<GameObject, bool> active;
        public bool OnPreprocessAvatar(GameObject avatar) => active?.Invoke(avatar) ?? true;

        internal static async Task Build(IVRCSdkAvatarBuilderApi sdk, GameObject target, string blueprint, IAvatarCapture capture)
        {
            bool started = false, captured = false;
            Exception failure = null;
            bool OnClone(GameObject clone)
            {
                try
                {
                    if (captured || failure != null || !clone.TryGetComponent<PipelineManager>(out var manager) ||
                        manager.blueprintId != blueprint || clone.GetComponent<VRC.SDK3.VRCTestMarker>())
                        throw new InvalidDataException("Unexpected SDK build target or duplicate avatar callback.");
                    capture.Capture(clone);
                    captured = true;
                    return true;
                }
                catch (Exception e)
                {
                    failure = e;
                    return false;
                }
            }
            void Start(object sender, object obj)
            {
                if (started || obj as GameObject != target)
                {
                    failure = new InvalidOperationException("Unexpected SDK build during avatar capture.");
                    active = null;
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
                sdk.OnSdkBuildStart -= Start;
            }
        }
    }
}
#endif
