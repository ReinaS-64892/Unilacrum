// Runs only inside the disposable verification project created by Prepare.cs.
// There is no user-supplied bundle path and no upload code in this process.
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using UnityEditor;
using UnityEditor.XR.Management;
using UnityEngine;
using UnityEngine.XR.Management;
using VRC.Core;
using VRC.SDK3.Avatars.Components;

namespace Unilacrum.Verification
{
    public static class VerifyUpload
    {
        public static void Run()
        {
            if (!Application.isBatchMode || EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64 ||
                new DirectoryInfo(Directory.GetCurrentDirectory()).Name != "Verifier")
                throw new InvalidOperationException("Expected the isolated Win64 verifier.");

            const string sdkSettings = "Packages/com.vrchat.base/Editor/XR/XRGeneralSettings.asset";
            var settings = AssetDatabase.LoadAssetAtPath<XRGeneralSettingsPerBuildTarget>(sdkSettings);
            if (settings) EditorBuildSettings.AddConfigObject(XRGeneralSettings.k_SettingsKey, settings, true);

            string id = Environment.GetEnvironmentVariable("ULAC_AVATAR_ID");
            string expectedBlueprint = Environment.GetEnvironmentVariable("ULAC_ANONYMOUS_CHECK") == "1" ? "" : id;
            string ticket = Environment.GetEnvironmentVariable("ULAC_VERIFY_TICKET");
            if (string.IsNullOrEmpty(id) || !Guid.TryParseExact(ticket, "N", out _))
                throw new InvalidOperationException("Missing verification request.");

            int error = 0;
            void OnLog(string message, string stack, LogType type)
            {
                if (type is LogType.Error or LogType.Assert or LogType.Exception)
                    Interlocked.Exchange(ref error, 1);
            }

            Application.logMessageReceivedThreaded += OnLog;
            try
            {
                var bundle = AssetBundle.LoadFromFile(Path.GetFullPath("../upload.vrca"));
                if (!bundle) throw new InvalidDataException("Unable to open the generated bundle.");
                try
                {
                    string path = bundle.GetAllAssetNames().Single();
                    if (!Regex.IsMatch(path, @"\Aassets/prefab-id-v1_" + Regex.Escape(id) + @"_[0-9]{10}\.prefab\z") ||
                        bundle.isStreamedSceneAssetBundle || bundle.name != Path.GetFileName(path) + ".unity3d")
                        throw new InvalidDataException("Unexpected avatar container.");
                    var root = bundle.LoadAsset<GameObject>(path);
                    if (!root || root.name != Path.GetFileNameWithoutExtension(path) ||
                        !root.TryGetComponent<PipelineManager>(out var manager) || manager.blueprintId != expectedBlueprint ||
                        root.GetComponentInChildren<VRC.SDK3.VRCTestMarker>(true) ||
                        !root.GetComponent<VRCAvatarDescriptor>() ||
                        !root.TryGetComponent<Animator>(out var animator) || !animator.avatar || !animator.avatar.isValid)
                        throw new InvalidDataException("Invalid uploaded prefab, blueprint, descriptor or rig.");
                    if (root.GetComponentsInChildren<Transform>(true).Any(t =>
                        GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject) != 0))
                        throw new InvalidDataException("Missing scripts on the generated avatar.");
                    if (!root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(r => r.sharedMesh) &&
                        !root.GetComponentsInChildren<MeshFilter>(true).Any(f => f.sharedMesh))
                        throw new InvalidDataException("No geometry on the generated avatar.");
                }
                finally { bundle.Unload(true); }
            }
            finally { Application.logMessageReceivedThreaded -= OnLog; }

            if (Volatile.Read(ref error) != 0)
                throw new InvalidDataException("Unity reported an error while loading the generated avatar.");
            using var proof = new StreamWriter(File.Open("../verified", FileMode.CreateNew, FileAccess.Write));
            proof.Write(ticket);
        }
    }
}
