// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace Unilacrum.Editor
{
    public static class BundleBuilder
    {
        [Serializable]
        public class Report
        {
            public string asset, bundle, target, compression, unity;
            public long bytes;
        }

        // Use a fresh directory so stale outputs cannot be mistaken for success.
        public static string Build(string asset, string bundle, string output, BuildTarget target, string compression)
        {
            if (!Regex.IsMatch(bundle, @"\A[a-z0-9][a-z0-9_-]*\z"))
                throw new ArgumentException("Use lowercase letters, digits, '-' or '_' for the bundle name.");
            if (!asset.StartsWith("Assets/", StringComparison.Ordinal) ||
                !asset.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) ||
                !AssetDatabase.LoadAssetAtPath<GameObject>(asset))
                throw new ArgumentException("Expected an imported prefab under Assets.");
            if (target != EditorUserBuildSettings.activeBuildTarget)
                throw new ArgumentException("Select the target at startup with -buildTarget.");
            var options = compression switch
            {
                "lz4" => BuildAssetBundleOptions.ChunkBasedCompression,
                "lzma" => BuildAssetBundleOptions.None,
                "none" => BuildAssetBundleOptions.UncompressedAssetBundle,
                _ => throw new ArgumentException("Expected lz4, lzma or none.")
            };
            var dir = new DirectoryInfo(output);
            if (dir.Exists || dir.Name.Equals(bundle, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose a new output directory named differently from the bundle.");
            dir.Create();
            var builds = new[] { new AssetBundleBuild { assetBundleName = bundle, assetNames = new[] { asset } } };
            var manifest = BuildPipeline.BuildAssetBundles(dir.FullName, builds,
                options | BuildAssetBundleOptions.StrictMode, target);
            var file = new FileInfo(Path.Combine(dir.FullName, bundle));
            if (!manifest || Array.IndexOf(manifest.GetAllAssetBundles(), bundle) < 0 ||
                !file.Exists || file.Length == 0)
                throw new IOException("AssetBundle build failed.");
            var report = new Report { asset = asset, bundle = bundle, target = target.ToString(),
                compression = compression, unity = Application.unityVersion, bytes = file.Length };
            File.WriteAllText(Path.Combine(dir.FullName, "report.json"), JsonUtility.ToJson(report, true));
            return file.FullName;
        }

        public static void Run()
        {
            var args = Environment.GetCommandLineArgs();
            string Required(string key)
            {
                int i = Array.IndexOf(args, key);
                if (i < 0 || i + 1 >= args.Length || args[i + 1].StartsWith("-"))
                    throw new ArgumentException("Missing " + key);
                return args[i + 1];
            }
            Build(Required("-ulacAsset"), Required("-ulacBundle"), Required("-ulacOutput"),
                EditorUserBuildSettings.activeBuildTarget, Required("-ulacCompression"));
        }
    }
}
