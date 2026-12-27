// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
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
using UnityEngine.Rendering;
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
            bool minimal = Environment.GetEnvironmentVariable("ULAC_VERIFY_MINIMAL") == "1";
            var before = output == "writer" ? null : await Load("../writer.vrca", id, expectedBlueprint, output, minimal);
            var after = await Load("../upload.vrca", id, expectedBlueprint, output, minimal);
            if (before != null)
            {
                int inherited = Compare(before, after);
                if (inherited != 0) File.WriteAllText("../inherited-queues", inherited.ToString());
            }
            using var proof = new StreamWriter(File.Open("../verified", FileMode.CreateNew, FileAccess.Write));
            proof.Write(ticket);
        }

        static async Task<(string field, string value)[]> Load(string file, string id, string expectedBlueprint, string output,
            bool minimal)
        {
            string stage = "load", error = null;
            void OnLog(string message, string stack, LogType type)
            {
                if (type is LogType.Error or LogType.Assert or LogType.Exception)
                    Interlocked.CompareExchange(ref error, stage, null);
            }

            (string field, string value)[] result = null;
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
                        !root.TryGetComponent<Animator>(out var animator))
                        throw new InvalidDataException("Invalid uploaded prefab, blueprint, descriptor or Animator.");
                    if (root.GetComponentsInChildren<Transform>(true).Any(t =>
                        GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject) != 0))
                        throw new InvalidDataException("Missing scripts on the generated avatar.");
                    if (minimal)
                    {
                        if (animator.avatar || root.transform.childCount != 0 || root.GetComponents<Component>().Length != 4)
                            throw new InvalidDataException("Expected only Transform, Animator, descriptor and pipeline on one object.");
                    }
                    else
                    {
                        if (!animator.avatar || !animator.avatar.isValid)
                            throw new InvalidDataException("Missing or invalid uploaded rig.");
                        if (!root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(r => r.sharedMesh) &&
                            !root.GetComponentsInChildren<MeshFilter>(true).Any(f => f.sharedMesh))
                            throw new InvalidDataException("No geometry on the generated avatar.");
                    }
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
        static IEnumerable<(string field, string value)> Structure(GameObject root, bool keepLoaded)
        {
            yield return ("Prefab.name", root.name);
            foreach (var c in root.GetComponentsInChildren<Component>(true))
            {
                yield return ("Component", c.GetType().FullName);
                if (c is Transform t) yield return ("Transform", $"{t.childCount}/{t.name}");
                if (c is Renderer renderer)
                    yield return ("Renderer.sharedMaterials", string.Concat(renderer.sharedMaterials.Select(m => m && m.shader ? "1" : "0")));
                if (c is SkinnedMeshRenderer skin) yield return ("SkinnedMeshRenderer.sharedMesh", MeshInfo(skin.sharedMesh));
                if (c is MeshFilter filter) yield return ("MeshFilter.sharedMesh", MeshInfo(filter.sharedMesh));
                if (c is ParticleSystemRenderer particles) yield return ("ParticleSystemRenderer.mesh", MeshInfo(particles.mesh));
                if (c is AudioSource audio) yield return ("AudioSource.clip", audio.clip ? audio.clip.samples.ToString() : "-");
                if (c is Camera camera) yield return ("Camera.targetTexture", camera.targetTexture ? "1" : "0");
                if (c is VRCAvatarDescriptor descriptor)
                {
                    yield return ("VRCAvatarDescriptor.expressionsMenu", descriptor.expressionsMenu ? "1" : "0");
                    yield return ("VRCAvatarDescriptor.expressionParameters", descriptor.expressionParameters ? "1" : "0");
                    foreach (var layer in descriptor.baseAnimationLayers.Concat(descriptor.specialAnimationLayers))
                        yield return ("AnimatorController.animationClips",
                            layer.animatorController ? layer.animatorController.animationClips.Length.ToString() : "-");
                }
            }
            // A clip or menu left pointing at a project material or texture
            // can duplicate an otherwise shared asset in the built bundle.
            if (keepLoaded)
            {
                var assets = EditorUtility.CollectDependencies(new UnityEngine.Object[] { root });
                foreach (var item in assets.Where(o => o is Mesh or Texture)
                    .Select(GraphicsInfo).OrderBy(s => s.field, StringComparer.Ordinal).ThenBy(s => s.value, StringComparer.Ordinal))
                    yield return item;
                var materials = assets.OfType<Material>().ToArray();
                if (materials.Any(m => !m || !m.shader))
                    throw new InvalidDataException("Missing shader on a loaded material.");
                foreach (var material in materials.OrderBy(m => m.name, StringComparer.Ordinal)
                    .ThenBy(m => m.shader.name, StringComparer.Ordinal).ThenBy(m => m.rawRenderQueue).ThenBy(m => m.renderQueue))
                {
                    yield return ("Material.name", material.name);
                    yield return ("Material.shader", material.shader.name);
                    yield return ("Material.rawRenderQueue", material.rawRenderQueue.ToString());
                    // The Writer compiles subshader 0. In a headless Editor
                    // the active subshader (or its fallback) can differ from
                    // the target player. Verify the authored Queue tag even
                    // when no graphics device can select a player pass.
                    if (material.rawRenderQueue == -1 && SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null &&
                        material.shader.subshaderCount > 0)
                    {
                        yield return ("Shader.Queue", material.shader.FindSubshaderTagValue(0, new ShaderTagId("Queue")).name);
                        yield return ("Material.inheritedRenderQueue", material.renderQueue.ToString());
                    }
                    else yield return ("Material.renderQueue", material.renderQueue.ToString());
                }
            }
        }

        static (string field, string value) GraphicsInfo(UnityEngine.Object asset) => asset switch
        {
            Mesh mesh => ("Mesh", $"{mesh.name}/{MeshInfo(mesh)}"),
            Texture texture => (texture.GetType().Name, $"{texture.name}/{texture.width}/{texture.height}"),
            _ => throw new InvalidDataException("Unknown graphics dependency.")
        };

        // Field labels are fixed by the verifier. Keep names, paths, IDs and
        // property values out of the Editor log even when validation fails.
        internal static int Compare((string field, string value)[] before, (string field, string value)[] after)
        {
            if (before.SequenceEqual(after)) return 0;
            var changes = new List<string>();
            int inherited = 0;
            foreach (var field in before.Concat(after).Select(p => p.field).Distinct())
            {
                var a = before.Where(p => p.field == field).Select(p => p.value).ToArray();
                var b = after.Where(p => p.field == field).Select(p => p.value).ToArray();
                if (a.Length != b.Length) changes.Add($"{field} 件数 {a.Length} → {b.Length}");
                else
                {
                    int mismatches = 0;
                    for (int i = 0; i < a.Length; i++)
                        if (a[i] != b[i]) mismatches++;
                    if (field == "Material.inheritedRenderQueue") inherited = mismatches;
                    else if (mismatches > 0) changes.Add($"{field} 不一致 {mismatches} 件");
                }
            }
            if (changes.Count == 0 && before.Select(p => p.field).SequenceEqual(after.Select(p => p.field))) return inherited;
            if (changes.Count == 0) changes.Add("コンポーネントの並び順");
            throw new InvalidDataException("Unity 再ビルド前後で階層または参照が変わりました。 " + string.Join("、", changes));
        }

        static string MeshInfo(Mesh mesh) => mesh ? $"{mesh.vertexCount}/{mesh.subMeshCount}/{mesh.blendShapeCount}" : "-";
    }
}
