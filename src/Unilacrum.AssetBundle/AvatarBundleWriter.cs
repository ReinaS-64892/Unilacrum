// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Unilacrum.AssetBundle
{
    /// <summary>Package a projected avatar without a Local Test marker.
    /// The caller supplies a separate destination or anonymous verification profile.
    /// No SDK pipeline, ownership checks or network operations run here.</summary>
    public static class AvatarBundleWriter
    {
        /// <summary>Write into an empty, seekable stream. The caller must discard
        /// the output on failure. The scene retains its original root name.</summary>
        public static void Write(Stream output, SceneDocument scene, AvatarProfile profile) =>
            Write(output, scene, profile, BundleTarget.StandaloneWindows64);

        public static void Write(Stream output, SceneDocument scene, AvatarProfile profile, BundleTarget target)
        {
            if (output == null) throw new ArgumentNullException(nameof(output));
            if (scene == null) throw new ArgumentNullException(nameof(scene));
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (!output.CanWrite || !output.CanSeek || output.Position != 0 || output.Length != 0)
                throw new ArgumentException("Expected an empty seekable output.", nameof(output));
            if (profile.ContainerId.Length == 0 || profile.TestMarker != null)
                throw new ArgumentException("Expected an assigned or anonymous avatar profile.", nameof(profile));
            var root = scene.Roots.Single();
            string original = root.Name;
            string name;
            if (root.Snapshots.TryGetValue("AvatarPacking", out var layout))
            {
                name = layout["name"].GetValue<string>();
                if (profile.BlueprintId.Length == 0 ||
                    !Regex.IsMatch(name, @"\Aprefab-id-v1_" + Regex.Escape(profile.BlueprintId) + @"_[0-9]{10}\z"))
                    throw new InvalidDataException("Build report does not match the requested avatar.");
            }
            else
            {
                int a = RandomNumberGenerator.GetInt32(100000), b = RandomNumberGenerator.GetInt32(100000);
                name = FormattableString.Invariant($"prefab-id-v1_{profile.ContainerId}_{a:D5}{b:D5}");
            }
            try
            {
                root.Name = name;
                PrefabBundleWriter.Write(output, scene, name + ".prefab.unity3d",
                    target, BundleCompression.LzmaAuto, profile);
                long limit = target == BundleTarget.Android ? 10 : 200;
                if (output.Length > limit * 1024 * 1024)
                    throw new InvalidDataException($"Compressed avatar exceeds the {limit} MiB download limit for {target}.");
            }
            finally { root.Name = original; }
        }
    }
}
