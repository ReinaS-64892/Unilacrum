// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
#if UNITY_EDITOR && ULAC_VRC_BASE && ULAC_VRC_AVATARS
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;
using PackageSource = UnityEditor.PackageManager.PackageSource;

namespace Unilacrum.VRChat
{
    // One private job directory, outside Assets and the SDK's output tree.
    internal sealed class BuildWorkspace : IDisposable
    {
        static Assembly adapter;
        readonly string package = PackageInfo.FindForAssembly(typeof(BuildWorkspace).Assembly).resolvedPath;
        readonly string directory = Path.GetFullPath("Temp/Unilacrum-" + Guid.NewGuid().ToString("N"));
        string Project => Path.Combine(directory, "Verifier");
        public string Scene => Path.Combine(directory, "capture.ulac");
        internal string Bundle => Path.Combine(directory, "upload.vrca");
        internal string WriterBundle => Path.Combine(directory, "writer.vrca");
        string verification = "writer";
        readonly bool minimal;

        public BuildWorkspace(bool minimal) => this.minimal = minimal;

        static ProcessStartInfo Command(string file, string arguments, string cwd) =>
            new ProcessStartInfo(file, arguments) {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = cwd,
                RedirectStandardOutput = true, RedirectStandardError = true
            };

        static async Task Run(ProcessStartInfo info, string stage, CancellationToken cancel, string editorLog = null)
        {
            cancel.ThrowIfCancellationRequested();
            // The Editor starts long-lived helpers that can inherit output pipes.
            // Use a private log file so those helpers cannot delay verification.
            if (editorLog != null) info.RedirectStandardOutput = info.RedirectStandardError = false;
            using var process = Process.Start(info) ?? throw new IOException("Could not start " + stage);
            var output = editorLog == null ? process.StandardOutput.ReadToEndAsync() : Task.FromResult("");
            var errors = editorLog == null ? process.StandardError.ReadToEndAsync() : Task.FromResult("");
            // Both streams must be drained concurrently. Do not remove temporary
            // files while the SDK, compiler, or the child Editor is using them.
            if (!await Task.Run(() => process.WaitForExit(600_000)))
            {
                process.Kill();
                throw new TimeoutException(stage + " timed out.");
            }
            var streams = Task.WhenAll(output, errors);
            if (await Task.WhenAny(streams, Task.Delay(5000)) != streams)
                throw new TimeoutException(stage + " did not close its output.");
            await streams;
            cancel.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
            {
                string details = (errors.Result + "\n" + output.Result).Trim();
                if (editorLog != null && File.Exists(editorLog))
                    details = string.Join("\n", File.ReadLines(editorLog).Where(line =>
                        line.Contains("error CS") || line.Contains("Exception:") || line.StartsWith("Aborting batchmode")).Take(5));
                if (details.Length > 1600) details = details.Substring(0, 1600);
                throw new InvalidOperationException($"{stage} failed (exit {process.ExitCode}).\n{details}");
            }
        }

        public async Task<IAvatarCapture> Prepare(CancellationToken cancel)
        {
            if (Directory.Exists(directory)) throw new IOException("Avatar build directory already exists.");
            var start = Command("dotnet", "run --file Tools~/Prepare.cs", package);
            var env = start.EnvironmentVariables;
            env["ULAC_PACKAGE"] = package;
            env["ULAC_BUILD_DIR"] = directory;
            env["ULAC_SDK_BASE"] = PackageInfo.FindForAssetPath("Packages/com.vrchat.base/package.json").resolvedPath;
            env["ULAC_SDK_AVATARS"] = PackageInfo.FindForAssetPath("Packages/com.vrchat.avatars/package.json").resolvedPath;
            env["UnityManaged"] = Path.Combine(EditorApplication.applicationContentsPath, "Managed/UnityEngine");
            env["UlacEditorAssembly"] = typeof(IAvatarCapture).Assembly.Location;
            await Run(start, "Unilacrum tool build", cancel);

            // Only load our public adapter and its own managed dependencies, once
            // per Editor domain. No DLLs are installed into the user's Assets.
            if (adapter == null)
            {
                string output = Path.Combine(directory, "tools/bin/Unilacrum.AvatarCapture/release");
                Assembly Load(string name) => Assembly.Load(File.ReadAllBytes(Path.Combine(output, name + ".dll")));
                foreach (string name in new[] { "System.Runtime.CompilerServices.Unsafe", "Google.Protobuf",
                    "Unilacrum.Exchange", "Unilacrum.Unity.Runtime" })
                    if (!AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == name))
                        Load(name);
                adapter = Load("Unilacrum.AvatarCapture");
            }
            return adapter.CreateInstance("Unilacrum.VRChat.UploadCapture") as IAvatarCapture ??
                throw new InvalidOperationException("Cannot create the Unilacrum capture adapter.");
        }

        public async Task Write(string containerId, bool anonymous, CancellationToken cancel)
        {
            var start = Command("dotnet", "tools/bin/Unilacrum.AvatarWriter/release/Unilacrum.AvatarWriter.dll", directory);
            start.EnvironmentVariables["ULAC_AVATAR_ID"] = containerId;
            start.EnvironmentVariables["ULAC_ANONYMOUS_CHECK"] = anonymous ? "1" : "0";
            await Run(start, "Unilacrum Writer", cancel);
            if (!File.Exists(Bundle) || new FileInfo(Bundle).Length == 0)
                throw new InvalidDataException("The Writer produced no avatar.");
        }

        public async Task Rebuild(AvatarRebuild rebuild, string id, bool anonymous, CancellationToken cancel)
        {
            // Keep the SDK upload path identical in both experiments. If Unity
            // fails there is no fallback to the Writer or SDK build.
            File.Move(Bundle, WriterBundle);
            await rebuild.Build(this, id, anonymous, cancel);
            verification = rebuild.KeepLoaded ? "loaded" : "project";
        }

        void CreateVerifier()
        {
            // Resolve only the SDK dependency closure. Using local file: packages
            // avoids a second download and keeps project Editor extensions out.
            var packages = PackageInfo.GetAllRegisteredPackages().ToDictionary(p => p.name);
            var deps = new Dictionary<string, string>();
            void Add(string name)
            {
                if (deps.ContainsKey(name)) return;
                var p = packages[name];
                deps.Add(name, p.source == PackageSource.BuiltIn ? p.version : "file:" + p.resolvedPath.Replace('\\', '/'));
                foreach (var child in p.resolvedDependencies) Add(child.name);
            }
            Add("com.vrchat.base");
            Add("com.vrchat.avatars");
            foreach (var p in packages.Values)
                if (p.source == PackageSource.BuiltIn && p.name.StartsWith("com.unity.modules.", StringComparison.Ordinal))
                    Add(p.name);
            Directory.CreateDirectory(Path.Combine(Project, "Packages"));
            Directory.CreateDirectory(Path.Combine(Project, "ProjectSettings"));
            Directory.CreateDirectory(Path.Combine(Project, "Assets/Editor"));
            File.WriteAllText(Path.Combine(Project, "Packages/manifest.json"), JsonConvert.SerializeObject(new { dependencies = deps }));
            File.WriteAllText(Path.Combine(Project, "ProjectSettings/ProjectVersion.txt"),
                "m_EditorVersion: " + Application.unityVersion + "\n");
            File.Copy(Path.Combine(package, "Tools~/VerifyUpload.cs"), Path.Combine(Project, "Assets/Editor/VerifyUpload.cs"));
        }

        // Keep the blueprint and file metadata from before the load. No caller
        // of the publishing step supplies an arbitrary SDK or Local Test path.
        internal sealed class VerifiedAvatar
        {
            readonly string blueprint;
            readonly DateTime written;
            public string BundlePath { get; }
            public long Length { get; }

            VerifiedAvatar(string blueprint, string path)
            {
                this.blueprint = blueprint;
                BundlePath = path;
                var file = new FileInfo(path);
                written = file.LastWriteTimeUtc;
                Length = file.Length;
            }

            internal static async Task<VerifiedAvatar> Load(BuildWorkspace job, string destination, CancellationToken cancel)
            {
                var avatar = new VerifiedAvatar(destination, job.Bundle);
                await job.VerifyInEditor(destination, cancel);
                avatar.Check(destination);
                return avatar;
            }

            public void Check(string destination)
            {
                if (blueprint != destination)
                    throw new InvalidOperationException("The checked avatar has a different blueprint.");
                var file = new FileInfo(BundlePath);
                if (!file.Exists || file.Length != Length || file.LastWriteTimeUtc != written)
                    throw new IOException("The avatar changed after the load check started.");
            }
        }

        public Task<VerifiedAvatar> Verify(string blueprint, CancellationToken cancel) =>
            VerifiedAvatar.Load(this, blueprint, cancel);

        // An anonymous load check cannot produce an object accepted by Send.
        public Task VerifyAnonymous(string temporaryId, CancellationToken cancel) =>
            VerifyInEditor(temporaryId, cancel, anonymous: true);

        async Task VerifyInEditor(string containerId, CancellationToken cancel, bool anonymous = false)
        {
            CreateVerifier();
            string ticket = Guid.NewGuid().ToString("N");
            string proof = Path.Combine(directory, "verified");
            if (File.Exists(proof)) throw new IOException("Unexpected verification result.");
            string log = Path.Combine(directory, "verification.log");
            var start = Command(EditorApplication.applicationPath,
                "-batchmode -nographics -job-worker-count 2 -buildTarget Win64 -projectPath Verifier " +
                "-executeMethod Unilacrum.Verification.VerifyUpload.Run -logFile \"" + log + "\"", directory);
            start.EnvironmentVariables["ULAC_AVATAR_ID"] = containerId;
            start.EnvironmentVariables["ULAC_ANONYMOUS_CHECK"] = anonymous ? "1" : "0";
            start.EnvironmentVariables["ULAC_VERIFY_OUTPUT"] = verification;
            start.EnvironmentVariables["ULAC_VERIFY_MINIMAL"] = minimal ? "1" : "0";
            start.EnvironmentVariables["ULAC_VERIFY_TICKET"] = ticket;
            await Run(start, "Unity avatar load check", cancel, log);
            if (!File.Exists(proof) || File.ReadAllText(proof) != ticket)
                throw new InvalidDataException("The isolated Editor did not confirm the avatar load.");
            string queues = Path.Combine(directory, "inherited-queues");
            if (File.Exists(queues) && int.TryParse(File.ReadAllText(queues), out int count) && count > 0)
                Debug.LogWarning($"材質 {count} 件で、描画デバイスのない検査用 Editor が解決した描画順が異なります。" +
                    "材質の上書き設定とシェーダーの Queue タグは一致しています。実際の描画順は Windows 上で確認してください。");
        }

        public void Dispose()
        {
            try { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
            catch (Exception e) { Debug.LogWarning("Could not clean up the temporary avatar build. " + e.Message); }
        }
    }
}
#endif
