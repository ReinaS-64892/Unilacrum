// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
#if UNITY_EDITOR && ULAC_VRC_BASE && ULAC_VRC_AVATARS
using System;
using System.IO;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace Unilacrum.VRChat
{
    // A single disposable imported Prefab. The marker contains no data or
    // paths. Only a synchronous import from the current build can produce it.
    [ScriptedImporter(1, Extension, AllowCaching = false)]
    public sealed class VerificationPrefabImporter : ScriptedImporter
    {
        const string Extension = "ulacverify";
        static string pending;
        static Action<AssetImportContext> populate;

        public override void OnImportAsset(AssetImportContext context)
        {
            if (context.assetPath != pending || populate == null)
            {
                context.LogImportError("No active Unilacrum verification build.");
                return;
            }
            populate(context);
        }

        internal static async Task WithPrefab(string name, Action<AssetImportContext> stage, Func<string, Task> build)
        {
            string path = $"Assets/{name}.{Extension}";
            if (pending != null || File.Exists(path + ".meta") || File.Exists(path))
                throw new IOException("The temporary avatar Prefab path is in use.");
            using (File.Open(path, FileMode.CreateNew, FileAccess.Write)) { }
            try
            {
                pending = path;
                Exception failure = null;
                populate = context =>
                {
                    try { stage(context); }
                    catch (Exception e)
                    {
                        failure = e;
                        context.LogImportError(e.Message);
                    }
                };
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                populate = null;
                if (failure != null) throw new InvalidDataException("Avatar Prefab import failed.", failure);
                if (!AssetDatabase.LoadAssetAtPath<GameObject>(path))
                    throw new InvalidDataException("Could not import the temporary avatar Prefab.");
                await build(path);
            }
            finally
            {
                populate = null;
                pending = null;
                if (!AssetDatabase.DeleteAsset(path) && (File.Exists(path) || File.Exists(path + ".meta")))
                    throw new IOException("Could not remove the temporary avatar Prefab: " + path);
            }
        }
    }
}
#endif
