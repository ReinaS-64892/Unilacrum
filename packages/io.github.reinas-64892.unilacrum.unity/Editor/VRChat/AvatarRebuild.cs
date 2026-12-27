// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
#if UNITY_EDITOR && ULAC_VRC_BASE && ULAC_VRC_AVATARS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEditor.Build.Reporting;
using UnityEngine;
using VRC.Core;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;

namespace Unilacrum.VRChat
{
    internal enum AvatarOutput { Writer, UnityProject, UnityLoaded }

    // The SDK destroys its processed clone after Build. Remember the sources
    // at each component slot without keeping the clone alive.
    internal sealed class AvatarRebuild : IDisposable
    {
        sealed class Slot
        {
            public Type Type;
            public string Path;
            public readonly Dictionary<string, Object> Sources = new();
        }

        readonly List<Slot> slots = new();
        readonly RebuildSources sources;
        public bool KeepLoaded { get; }

        public AvatarRebuild(AvatarOutput output, GameObject root)
        {
            if (output is not (AvatarOutput.UnityProject or AvatarOutput.UnityLoaded))
                throw new ArgumentOutOfRangeException(nameof(output));
            KeepLoaded = output == AvatarOutput.UnityLoaded;
            sources = new RebuildSources(root, KeepLoaded);
        }

        public void Dispose() => sources.Dispose();

        // Instantiate reports an error for non-readable Texture2D objects.
        // Copy through the Editor serializer to keep the original mip data,
        // texture settings and read/write flag on the temporary subasset.
        internal static Object Duplicate(Object source)
        {
            if (source is not Texture2D image || image.isReadable) return Object.Instantiate(source);
            var copy = new Texture2D(2, 2, TextureFormat.RGBA32, false, !image.isDataSRGB);
            try
            {
                EditorUtility.CopySerialized(image, copy);
                if (copy.width != image.width || copy.height != image.height || copy.format != image.format ||
                    copy.mipmapCount != image.mipmapCount || copy.isDataSRGB != image.isDataSRGB || copy.isReadable)
                    throw new InvalidDataException("再ビルド用 Texture2D の形式または設定が変わりました。");
                return copy;
            }
            catch
            {
                Object.DestroyImmediate(copy);
                throw;
            }
        }

        // Traverse serialized references, including hidden arrays. Hierarchy
        // links are already remapped by Instantiate. m_Script must be bound to
        // the project's MonoScript or the imported Prefab has missing scripts.
        internal static void References(Object owner, Object target, Transform root, Func<string, Object, Object> bind)
        {
            using var data = new SerializedObject(owner);
            using var output = target ? new SerializedObject(target) : null;
            using var p = data.GetIterator();
            bool children = true;
            while (p.Next(children))
            {
                children = p.propertyType == SerializedPropertyType.Generic;
                if (p.depth == 0 && (p.name is "m_CorrespondingSourceObject" or "m_PrefabInstance" or
                    "m_PrefabAsset" or "m_GameObject" || owner is Transform && p.name is ("m_Father" or "m_Children")))
                {
                    children = false;
                    continue;
                }
                if (p.propertyType != SerializedPropertyType.ObjectReference) continue;
                var value = p.objectReferenceValue;
                if (!value) continue;
                var t = value is Component component ? component.transform : (value as GameObject)?.transform;
                if (t && root && t.IsChildOf(root)) continue;
                var replacement = bind(p.propertyPath, value);
                if (output == null || replacement == value) continue;
                using var destination = output.FindProperty(p.propertyPath);
                if (destination == null || destination.propertyType != SerializedPropertyType.ObjectReference)
                    throw new InvalidDataException("Missing staged asset reference " + p.propertyPath);
                destination.objectReferenceValue = replacement;
            }
            if (output != null && output.hasModifiedProperties) output.ApplyModifiedPropertiesWithoutUndo();
        }

        public void Capture(GameObject clone)
        {
            foreach (var component in clone.GetComponentsInChildren<Component>(true))
            {
                if (!component) throw new InvalidDataException("Missing component on the processed avatar.");
                var slot = new Slot { Type = component.GetType(),
                    Path = AnimationUtility.CalculateTransformPath(component.transform, clone.transform) };
                References(component, null, clone.transform, (key, asset) =>
                {
                    slot.Sources.Add(key, sources.Capture(asset));
                    return asset;
                });
                slots.Add(slot);
            }
        }

        internal static Object ProjectAsset(Object asset, string slot)
        {
            if (!asset || string.IsNullOrEmpty(AssetDatabase.GetAssetPath(asset)))
                throw new InvalidDataException("再ビルド用の原本を参照できません。 " + slot);
            return asset;
        }

        void Populate(AssetImportContext context, GameObject loaded)
        {
            var root = Object.Instantiate(loaded);
            root.name = loaded.name;
            var assets = KeepLoaded ? new LoadedAvatarAssets(context, root.transform, sources) : null;

            var components = root.GetComponentsInChildren<Component>(true);
            if (components.Length != slots.Count)
                throw new InvalidDataException("Component count changed before the Unity rebuild.");
            for (int i = 0; i < components.Length; i++)
            {
                var component = components[i];
                var slot = slots[i];
                if (!component || component.GetType() != slot.Type ||
                    AnimationUtility.CalculateTransformPath(component.transform, root.transform) != slot.Path)
                    throw new InvalidDataException("Component hierarchy changed before the Unity rebuild.");
                int bound = 0;
                References(component, component, root.transform, (key, value) =>
                {
                    if (!slot.Sources.TryGetValue(key, out var source))
                        throw new InvalidDataException($"Unexpected reference on {slot.Type.Name}.{key}");
                    bound++;
                    string field = slot.Type.Name + "." + key;
                    return KeepLoaded ? assets.Bind(value, source, field) : sources.Resolve(source, field);
                });
                if (bound != slot.Sources.Count)
                    throw new InvalidDataException("Missing reference on " + slot.Type.Name);
            }
            sources.Attach(context);
            context.AddObjectToAsset("avatar", root);
            context.SetMainObject(root);
        }

        public async Task Build(BuildWorkspace job, string id, bool anonymous, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            var bundle = UnityEngine.AssetBundle.LoadFromFile(job.WriterBundle);
            if (!bundle) throw new InvalidDataException("Unilacrum の出力を読み込めません。");
            try
            {
                string address = bundle.GetAllAssetNames().Single();
                string name = Path.GetFileNameWithoutExtension(address);
                string filename = bundle.name;
                if (bundle.isStreamedSceneAssetBundle ||
                    !Regex.IsMatch(address, @"\Aassets/prefab-id-v1_" + Regex.Escape(id) + @"_[0-9]{10}\.prefab\z") ||
                    filename != name + ".prefab.unity3d")
                    throw new InvalidDataException("Unexpected Writer avatar container.");
                var loaded = bundle.LoadAsset<GameObject>(address);
                if (!loaded || loaded.name != name || !loaded.GetComponent<VRCAvatarDescriptor>() ||
                    !AvatarBuilder.Matches(loaded.GetComponent<PipelineManager>(), anonymous ? "" : id) ||
                    loaded.GetComponentInChildren<VRC.SDK3.VRCTestMarker>(true))
                    throw new InvalidDataException("Unexpected Writer avatar or blueprint.");

                await VerificationPrefabImporter.WithPrefab(name, context => Populate(context, loaded), async path =>
                {
                    // Ensure the build has no live dependency on the Writer file.
                    await bundle.UnloadAsync(true);
                    bundle = null;
                    cancel.ThrowIfCancellationRequested();
                    var input = new AssetBundleBuild {
                        assetNames = new[] { path }, addressableNames = new[] { address }, assetBundleName = filename
                    };
                    var folder = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(job.Scene), "UnityBuild"));
                    var manifest = BuildPipeline.BuildAssetBundles(folder.FullName, new[] { input },
                        BuildAssetBundleOptions.StrictMode | BuildAssetBundleOptions.ForceRebuildAssetBundle,
                        BuildTarget.StandaloneWindows64);
                    cancel.ThrowIfCancellationRequested();
                    if (!manifest || manifest.GetAllAssetBundles().Single() != filename ||
                        manifest.GetAllDependencies(filename).Length != 0)
                        throw new InvalidDataException("Unity did not build a standalone avatar bundle.");
                    string result = Path.Combine(folder.FullName, filename);
                    CheckSize(folder.FullName, result);
                    File.Move(result, job.Bundle);
                });
            }
            finally { if (bundle) await bundle.UnloadAsync(true); }
        }

        static void CheckSize(string folder, string result)
        {
            var report = BuildReport.GetLatestReport();
            if (!report || report.summary.result != BuildResult.Succeeded || report.summary.totalErrors != 0 ||
                !string.Equals(Path.GetFullPath(report.summary.outputPath).TrimEnd('/', '\\'), folder,
                    StringComparison.OrdinalIgnoreCase) || report.packedAssets.Length == 0)
                throw new InvalidDataException("Missing Unity avatar build report.");
            long size = report.packedAssets.Sum(p => (long)p.overhead + p.contents.Sum(c => (long)c.packedSize));
            long bytes = new FileInfo(result).Length;
            if (bytes <= 0 || bytes > 200L * 1024 * 1024 || size > 500L * 1024 * 1024)
                throw new InvalidDataException("Invalid or oversized Unity avatar bundle.");
        }
    }
}
#endif
