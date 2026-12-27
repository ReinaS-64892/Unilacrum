// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using VRC.Core;
using VRC.SDK3.Avatars.Components;
using VRC.SDKBase.Editor.Api;
using Unilacrum.VRChat;
using AvatarBuilder = Unilacrum.VRChat.AvatarBuilder;

// Check the origin of the imported references while the temporary Prefab
// still exists. The two routes would otherwise look alike on this sample.
public sealed class RebuildWitness : AssetPostprocessor
{
    static int count;
    static AvatarOutput observed;
    internal static CancellationTokenSource CancelAfterImport;

    static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] from)
    {
        foreach (string path in imported.Where(p => p.EndsWith(".ulacverify", StringComparison.Ordinal)))
        {
            count++;
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (!prefab) continue;
            if (MinimalSample.Enabled)
            {
                if (!AvatarBuilder.IsMinimal(prefab))
                    throw new InvalidDataException("Unexpected temporary minimal Prefab.");
                continue;
            }
            var skin = prefab.GetComponentInChildren<SkinnedMeshRenderer>(true);
            var paths = new UnityEngine.Object[] { prefab.GetComponent<Animator>().avatar,
                prefab.GetComponentInChildren<Light>(true).cookie, prefab.GetComponentInChildren<Camera>(true).targetTexture }
                .Select(AssetDatabase.GetAssetPath).ToArray();
            var graphics = new[] { AssetDatabase.GetAssetPath(skin.sharedMesh), AssetDatabase.GetAssetPath(skin.sharedMaterial) };
            if (GeneratedSample.Enabled)
            {
                var d = prefab.GetComponent<VRCAvatarDescriptor>();
                var generated = new UnityEngine.Object[] { d.expressionsMenu, d.expressionsMenu.controls[0].subMenu,
                    d.expressionParameters, d.baseAnimationLayers[0].animatorController, d.baseAnimationLayers[0].mask,
                    d.baseAnimationLayers.Single(l => (int)l.type == 5).animatorController };
                if (!GeneratedSample.Released || generated.Any(o => !o || AssetDatabase.GetAssetPath(o) != path) ||
                    graphics.Any(p => p != path)) continue;
            }
            else paths = paths.Concat(graphics).ToArray();
            if (paths.All(p => p == path)) observed = AvatarOutput.UnityLoaded;
            if (paths.All(p => p != path && !string.IsNullOrEmpty(p))) observed = AvatarOutput.UnityProject;
            CancelAfterImport?.Cancel();
        }
    }

    internal static bool Matches(AvatarOutput output) =>
        count == (output == AvatarOutput.Writer ? 0 : 1) && observed == output &&
        !Directory.EnumerateFiles("Assets", "*.ulacverify*").Any();
}

// Only installed in the disposable project made by verify.sh. The SDK builder
// and load check are real. All operations involving an account are simulated.
public static class UploadSmoke
{
    const string Id = "avtr_12345678-abcd-4321-8765-abcdef123456";
    const string Other = "avtr_abcdef12-1234-4321-8765-abcdef123456";

    sealed class Service : IAvatarService
    {
        public string Publisher { get; set; } = "author";
        public VRCAvatar Record;
        public int Reservations, Consents, Sends;
        public bool Decline, NoUpdate, WrongReservationOwner, PartialUpdate, OtherPlatform;

        public Task<VRCAvatar> Reserve(VRCAvatar data, CancellationToken cancel)
        {
            Check(++Reservations == 1 && data.ReleaseStatus == "private" && data.Name == "Fixture", "Reservation");
            data.ID = Id;
            data.AuthorId = WrongReservationOwner ? "other" : Publisher;
            data.PendingUpload = true;
            Record = data;
            // Just an ID. Only a separate lookup can confirm the reservation.
            return Task.FromResult(new VRCAvatar { ID = Id });
        }

        public Task<VRCAvatar> Get(string id, CancellationToken cancel)
        {
            Check(id == Id, "Wrong request ID");
            return Task.FromResult(Record);
        }

        public Task CheckConsent(PipelineManager manager, VRCAvatar data)
        {
            Check(manager.blueprintId == data.ID && data.ID == Id, "Consent for wrong avatar");
            if (Decline) throw new OperationCanceledException();
            Consents++;
            return Task.CompletedTask;
        }

        public Task<VRCAvatar> Send(VRCAvatar data, string bundle, string thumbnail, Action<string, float> progress,
            CancellationToken cancel)
        {
            string folder = Path.GetDirectoryName(bundle);
            Check(Path.GetFileName(bundle) == "upload.vrca" && new FileInfo(bundle).Length > 0 &&
                File.Exists(Path.Combine(folder, "capture.ulac")) && File.Exists(Path.Combine(folder, "verified")),
                "Expected the verified Writer output");
            Check(data.ID == Id && Consents > Sends && !cancel.IsCancellationRequested, "Destination");
            Check(data.PendingUpload ? File.Exists(thumbnail) : thumbnail == null, "Thumbnail policy");
            Sends++;
            if (NoUpdate) return Task.FromResult(data);
            data.PendingUpload = false;
            data.Version++;
            data.UnityPackages = new List<VRCUnityPackage> {
                new VRCUnityPackage {
                    Platform = OtherPlatform ? "android" : "standalonewindows", UnityVersion = Application.unityVersion,
                    AssetUrl = "fixture-" + data.Version, AssetVersion = data.Version
                }
            };
            if (OtherPlatform) return Task.FromResult(data);
            Record = data;
            return Task.FromResult(PartialUpdate ? new VRCAvatar { ID = Id } : data);
        }
    }

    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    static async Task Fails<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new InvalidDataException("Expected " + typeof(T).Name);
    }

    // A fresh SDK project may recompile assemblies on the first Editor update.
    // Only the test harness resumes, and only before any build has started.
    const string Waiting = "Unilacrum.UploadSmoke.Waiting";
    static double earliestStart;
    public static void Run()
    {
        SessionState.SetBool(Waiting, true);
        Resume();
    }

    [InitializeOnLoadMethod]
    static void Resume()
    {
        if (!SessionState.GetBool(Waiting, false)) return;
        earliestStart = EditorApplication.timeSinceStartup + 2;
        EditorApplication.update -= WhenReady;
        EditorApplication.update += WhenReady;
    }

    static void WhenReady()
    {
        if (EditorApplication.isUpdating || EditorApplication.isCompiling)
        {
            earliestStart = EditorApplication.timeSinceStartup + 2;
            return;
        }
        if (EditorApplication.timeSinceStartup < earliestStart) return;
        EditorApplication.update -= WhenReady;
        SessionState.EraseBool(Waiting);
        Test();
    }

    static async void Test()
    {
        try
        {
            string comparison = Environment.GetEnvironmentVariable("ULAC_COMPARE_AVATAR");
            if (!string.IsNullOrEmpty(comparison))
            {
                await CompareBuild.Run(comparison, Id);
                EditorApplication.Exit(0);
                return;
            }
            var output = Environment.GetEnvironmentVariable("ULAC_TEST_REBUILD") switch {
                "UnityProject" => AvatarOutput.UnityProject,
                "UnityLoaded" => AvatarOutput.UnityLoaded,
                null or "" or "Writer" => AvatarOutput.Writer,
                _ => throw new InvalidDataException("Unknown test output.")
            };
            if (MinimalSample.Enabled)
            {
                var fake = new Service();
                bool offline = Environment.GetEnvironmentVariable("ULAC_CHECK_ONLY") == "1";
                await MinimalSample.Run(output, offline, fake);
                Check(fake.Sends == (offline ? 0 : 1) && fake.Sends == fake.Consents && fake.Sends == fake.Reservations,
                    "Unexpected account operation on minimal avatar");
                Debug.Log($"ULAC_MINIMAL_OK {output} offline={offline}");
                EditorApplication.Exit(0);
                return;
            }
            var scene = EditorSceneManager.OpenScene("Assets/Humanoid.unity");
            var root = scene.GetRootGameObjects().Single(o => o.GetComponent<VRCAvatarDescriptor>());
            Selection.objects = new UnityEngine.Object[] { root, root.transform.GetChild(0).gameObject };
            Check(!AvatarBuilder.Selected(), "Accepted multiple objects");
            Selection.activeGameObject = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Humanoid.prefab");
            Check(!AvatarBuilder.Selected(), "Accepted a prefab asset");
            Selection.activeGameObject = root;
            Check(AvatarBuilder.Selected() == root, "Scene selection");
            var descriptor = root.GetComponent<VRCAvatarDescriptor>();
            descriptor.enabled = false;
            Check(!AvatarBuilder.Selected(), "Accepted a disabled descriptor");
            descriptor.enabled = true;
            Check(EditorApplication.ExecuteMenuItem("Tools/Unilacrum/Build and Upload Selected Avatar..."), "Menu");
            var window = EditorWindow.GetWindow<AvatarUploadWindow>();
            Check(window.Output == AvatarOutput.Writer, "Rebuild was enabled by default");
            window.Output = output;
            Selection.activeGameObject = root.transform.GetChild(0).gameObject;
            Check(!await window.StartBuild(false), "Accepted a stale window selection");
            Selection.activeGameObject = root;
            Check(new AvatarBuildCallback().OnPreprocessAvatar(null), "Hook active before build");
            var pm = root.GetComponent<PipelineManager>();
            var service = new Service();
            Task<AvatarPublication> Open() => AvatarPublication.Open(root, pm.blueprintId, service, "Fixture", "", default);
            if (Environment.GetEnvironmentVariable("ULAC_CHECK_ONLY") == "1")
            {
                pm.blueprintId = null;
                Check(await window.StartBuild(false), "Menu check-only build failed");
                window.Close();
                Check(RebuildWitness.Matches(output), "Unexpected check-only Prefab dependencies or cleanup");
                Check(string.IsNullOrEmpty(pm.blueprintId) && !AvatarBuilder.Busy, "Check-only altered the blueprint");
                Debug.Log("ULAC_UPLOAD_OFFLINE_OK");
                EditorApplication.Exit(0);
                return;
            }
            window.Close();
            pm.blueprintId = "not-an-avatar";
            await Fails<InvalidDataException>(() => Open());
            pm.blueprintId = "";
            var wrong = new Service { WrongReservationOwner = true };
            await Fails<InvalidOperationException>(() => AvatarPublication.Open(root, "", wrong, "Fixture", "", default));
            Check(pm.blueprintId == "" && wrong.Sends == 0, "Assigned an unconfirmed reservation");
            var pending = await Open();
            Check(pending.NeedsThumbnail && pm.blueprintId == Id, "New blueprint");
            service.Record.ReleaseStatus = "public";
            await Fails<InvalidOperationException>(() => Open());
            service.Record.ReleaseStatus = "private";
            var retry = await Open();
            Check(retry.NeedsThumbnail && service.Reservations == 1, "Retry reserved another ID");
            service.Record.AuthorId = "other";
            await Fails<InvalidOperationException>(() => Open());
            service.Record.AuthorId = "author";
            string folder = null;

            async Task Verified(BuildWorkspace.VerifiedAvatar file)
            {
                folder = Path.GetDirectoryName(file.BundlePath);
                string writer = Path.Combine(folder, "writer.vrca");
                Check(File.Exists(writer) == (output != AvatarOutput.Writer), "Unexpected rebuild route");
                Check(RebuildWitness.Matches(output), "Unexpected Prefab dependencies or cleanup");
                if (output != AvatarOutput.Writer)
                    await CompareBuild.CheckRebuild(writer, file.BundlePath, Id, output);
                string image = Path.Combine(folder, "thumbnail.png");
                File.WriteAllText(image, "fixture");
                Task Send(bool confirm = true, CancellationToken token = default) =>
                    retry.Send(file, image, (_, bytes) => confirm && bytes > 0, null, token);
                await Fails<InvalidDataException>(() => retry.Send(file, null, (_, _) => true, null, default));
                await Fails<OperationCanceledException>(() => Send(false));
                await Fails<OperationCanceledException>(() => Send(true, new CancellationToken(true)));
                Check(service.Consents == 0, "Consent requested after cancellation");
                service.Decline = true;
                await Fails<OperationCanceledException>(() => Send());
                service.Decline = false;
                pm.blueprintId = Other;
                await Fails<InvalidOperationException>(() => Send());
                pm.blueprintId = Id;
                service.Publisher = "other";
                await Fails<InvalidOperationException>(() => Send());
                service.Publisher = "author";
                service.Record.ReleaseStatus = "public";
                await Fails<InvalidOperationException>(() => Send());
                service.Record.ReleaseStatus = "private";
                service.Record.Version++;
                await Fails<InvalidOperationException>(() => Send());
                service.Record.Version--;
                Check(service.Sends == 0, "Unexpected publication");
                await Send();
                Check(service.Record.ReleaseStatus == "private", "Published a new avatar publicly");
                service.Record.ReleaseStatus = "public";
                var existing = await Open();
                Check(!existing.NeedsThumbnail, "Expected an update");
                Task Update() => existing.Send(file, image, (_, _) => true, null, default);
                var originalPackages = service.Record.UnityPackages;
                service.Record.UnityPackages = new List<VRCUnityPackage> {
                    new VRCUnityPackage { Platform = "standalonewindows", AssetUrl = "changed" }
                };
                await Fails<InvalidOperationException>(Update);
                Check(service.Sends == 1, "Overwrote a concurrent Windows update");
                service.Record.UnityPackages = originalPackages;
                service.NoUpdate = true;
                await Fails<InvalidOperationException>(Update);
                service.NoUpdate = false;
                service.OtherPlatform = true;
                await Fails<InvalidOperationException>(Update);
                service.OtherPlatform = false;
                service.PartialUpdate = true;
                await Update();
                Check(service.Record.ReleaseStatus == "public", "Changed visibility on update");
                File.SetLastWriteTimeUtc(file.BundlePath, DateTime.UtcNow.AddHours(-1));
                await Fails<IOException>(Update);
                Check(service.Sends == 4, "Missing or extra publication");
            }

            Task Build() => AvatarBuilder.BuildAndVerify(root, Id, Debug.Log, Verified, default, output);
            string fault = Environment.GetEnvironmentVariable("ULAC_WORKER_TEST");
            if (fault == "cancel")
            {
                using var stop = new CancellationTokenSource();
                RebuildWitness.CancelAfterImport = stop;
                try
                {
                    await Fails<OperationCanceledException>(() =>
                        AvatarBuilder.BuildAndVerify(root, Id, Debug.Log, Verified, stop.Token, AvatarOutput.UnityLoaded));
                }
                finally { RebuildWitness.CancelAfterImport = null; }
                Check(stop.IsCancellationRequested && RebuildWitness.Matches(AvatarOutput.UnityLoaded) &&
                    !AvatarBuilder.Busy && folder == null && service.Consents == 0 && service.Sends == 0,
                    "Cancelling after Prefab import left assets or reached publication");
                Debug.Log("ULAC_UPLOAD_BLOCKED_cancel");
                EditorApplication.Exit(0);
                return;
            }
            if (fault == "missing" || fault == "exit")
            {
                bool rejected = false;
                try { await Build(); }
                catch (InvalidDataException e) when (fault == "missing" && e.Message.Contains("did not confirm"))
                {
                    rejected = true;
                }
                catch (InvalidOperationException e) when (fault == "exit" && e.Message.Contains("Simulated verification failure"))
                {
                    rejected = true;
                }
                Check(rejected && !AvatarBuilder.Busy && folder == null && service.Consents == 0 && service.Sends == 0,
                    "Worker failure reached the publication step");
                Check(new AvatarBuildCallback().OnPreprocessAvatar(null), "Hook leaked after failure");
                Debug.Log("ULAC_UPLOAD_BLOCKED_" + fault);
                EditorApplication.Exit(0);
                return;
            }
            await Build();
            Check(!AvatarBuilder.Busy && folder != null && !Directory.Exists(folder), "Cleanup");
            Check(new AvatarBuildCallback().OnPreprocessAvatar(null), "Hook leaked");
            Debug.Log("ULAC_UPLOAD_WORKFLOW_OK");
            EditorApplication.Exit(0);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(1);
        }
    }
}
