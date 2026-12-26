// Runs only inside the disposable verification project created by BuildWorkspace.
// There is no user-supplied bundle path and no upload code in this process.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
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
        public static async void Run()
        {
            if (!Application.isBatchMode || EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64 ||
                new DirectoryInfo(Directory.GetCurrentDirectory()).Name != "Verifier")
                throw new InvalidOperationException("Expected the isolated Win64 verifier.");

            try
            {
                await Verify();
                EditorApplication.Exit(0);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                EditorApplication.Exit(1);
            }
        }

        static async Task Verify()
        {
            const string sdkSettings = "Packages/com.vrchat.base/Editor/XR/XRGeneralSettings.asset";
            var settings = AssetDatabase.LoadAssetAtPath<XRGeneralSettingsPerBuildTarget>(sdkSettings);
            if (settings) EditorBuildSettings.AddConfigObject(XRGeneralSettings.k_SettingsKey, settings, true);

            string id = Environment.GetEnvironmentVariable("ULAC_AVATAR_ID");
            string expectedBlueprint = Environment.GetEnvironmentVariable("ULAC_ANONYMOUS_CHECK") == "1" ? "" : id;
            string ticket = Environment.GetEnvironmentVariable("ULAC_VERIFY_TICKET");
            if (string.IsNullOrEmpty(id) || !Guid.TryParseExact(ticket, "N", out _))
                throw new InvalidOperationException("Missing verification request.");

            string output = Environment.GetEnvironmentVariable("ULAC_VERIFY_OUTPUT");
            if (output is not ("writer" or "project" or "loaded"))
                throw new InvalidOperationException("Missing verification mode.");
            var before = output == "writer" ? null : await Load("../writer.vrca", id, expectedBlueprint, output);
            var after = await Load("../upload.vrca", id, expectedBlueprint, output);
            if (before != null && !before.SequenceEqual(after))
                throw new InvalidDataException("The Unity rebuild changed the avatar hierarchy or its asset references.");
            using var proof = new StreamWriter(File.Open("../verified", FileMode.CreateNew, FileAccess.Write));
            proof.Write(ticket);
        }

        static async Task<string[]> Load(string file, string id, string expectedBlueprint, string output)
        {
            string stage = "load", error = null;
            void OnLog(string message, string stack, LogType type)
            {
                if (type is LogType.Error or LogType.Assert or LogType.Exception)
                    Interlocked.CompareExchange(ref error, stage, null);
            }

            string[] result = null;
            Application.logMessageReceivedThreaded += OnLog;
            try
            {
                var bundle = AssetBundle.LoadFromFile(Path.GetFullPath(file));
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
                    if (output != "writer") result = Structure(root, output == "loaded").ToArray();
                }
                finally
                {
                    stage = "unload";
                    await bundle.UnloadAsync(true);
                }
            }
            finally { Application.logMessageReceivedThreaded -= OnLog; }

            if (Volatile.Read(ref error) != null)
                throw new InvalidDataException($"Unity reported an error during {error} of {Path.GetFileName(file)}.");
            return result;
        }

        // Importing an apparently valid Prefab can still drop references.
        // Compare in memory before issuing the verification ticket.
        static IEnumerable<string> Structure(GameObject root, bool keepLoaded)
        {
            yield return root.name;
            foreach (var c in root.GetComponentsInChildren<Component>(true))
            {
                yield return c.GetType().FullName;
                if (c is Transform t) yield return $"{t.childCount}/{t.name}";
                if (c is Renderer renderer)
                    yield return string.Concat(renderer.sharedMaterials.Select(m => m && m.shader ? "1" : "0"));
                if (c is SkinnedMeshRenderer skin) yield return MeshInfo(skin.sharedMesh);
                if (c is MeshFilter filter) yield return MeshInfo(filter.sharedMesh);
                if (c is ParticleSystemRenderer particles) yield return MeshInfo(particles.mesh);
                if (c is AudioSource audio) yield return audio.clip ? audio.clip.samples.ToString() : "-";
                if (c is Camera camera) yield return camera.targetTexture ? "1" : "0";
                if (c is VRCAvatarDescriptor descriptor)
                {
                    yield return descriptor.expressionsMenu ? "1" : "0";
                    yield return descriptor.expressionParameters ? "1" : "0";
                    foreach (var layer in descriptor.baseAnimationLayers.Concat(descriptor.specialAnimationLayers))
                        yield return layer.animatorController ? layer.animatorController.animationClips.Length.ToString() : "-";
                }
            }
            // A clip or menu left pointing at a project material or texture
            // can duplicate an otherwise shared asset in the built bundle.
            if (keepLoaded)
            {
                var assets = EditorUtility.CollectDependencies(new UnityEngine.Object[] { root });
                foreach (string item in assets.Where(o => o is Mesh or Material or Texture)
                    .Select(GraphicsInfo).OrderBy(s => s, StringComparer.Ordinal))
                    yield return item;
            }
        }

        static string GraphicsInfo(UnityEngine.Object asset) => asset switch
        {
            Mesh mesh => $"Mesh/{mesh.name}/{MeshInfo(mesh)}",
            Material material when material.shader =>
                $"Material/{material.name}/{material.shader.name}/{material.renderQueue}",
            Texture texture => $"{texture.GetType().Name}/{texture.name}/{texture.width}/{texture.height}",
            _ => throw new InvalidDataException("Missing shader on a loaded material.")
        };

        static string MeshInfo(Mesh mesh) => mesh ? $"{mesh.vertexCount}/{mesh.subMeshCount}/{mesh.blendShapeCount}" : "-";
    }
}
