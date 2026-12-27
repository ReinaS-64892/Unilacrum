// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Unilacrum.Yaml
{
    public static class UnityProject
    {
        private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".unity", ".prefab", ".asset", ".mat", ".anim", ".controller", ".overrideController",
            ".playable", ".mask", ".physicMaterial", ".physicsMaterial2D", ".yaml", ".yml"
        };

        public static bool IsYamlPath(string path) =>
            path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) ||
            TextExtensions.Contains(Path.GetExtension(path));

        // Never open the payload of an imported asset (FBX, texture, script, etc.).
        public static ReferenceIndex Scan(string projectRoot)
        {
            var root = Path.GetFullPath(projectRoot);
            return ScanDirectory(Path.Combine(root, "Assets"), root, true);
        }

        public static ReferenceIndex ScanDirectory(string directory) =>
            ScanDirectory(Path.GetFullPath(directory), Path.GetFullPath(directory), false);

        private static ReferenceIndex ScanDirectory(string directory, string root, bool recursive)
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Assets must not be a symbolic link.");
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = recursive, AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = false
            };
            var files = new HashSet<string>(Directory.EnumerateFiles(directory, "*", options));
            var diagnostics = new List<string>();
            var paths = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var file in files)
            {
                if (file.EndsWith(".meta", StringComparison.Ordinal))
                {
                    var target = file.Substring(0, file.Length - 5);
                    if (files.Contains(target) || Directory.Exists(target)) paths.Add(target);
                    else diagnostics.Add($"Orphan metadata: {Path.GetRelativePath(root, file)}");
                }
                else if (TextExtensions.Contains(Path.GetExtension(file))) paths.Add(file);
            }

            var assets = new List<UnityAsset>();
            foreach (var file in paths)
            {
                var path = Path.GetRelativePath(root, file).Replace('\\', '/');
                var content = files.Contains(file) && TextExtensions.Contains(Path.GetExtension(file))
                    ? Read(file, path) : null;
                var metadata = files.Contains(file + ".meta") ? Read(file + ".meta", path + ".meta") : null;
                try { assets.Add(new UnityAsset(path, content, metadata)); }
                catch (InvalidDataException ex)
                {
                    diagnostics.Add(ex.Message);
                    assets.Add(new UnityAsset(path, content));
                }
            }
            return new ReferenceIndex(assets, diagnostics);

            UnityYamlFile? Read(string file, string path)
            {
                try
                {
                    using var stream = File.OpenRead(file);
                    // Fail early on binary serialization before allocating a full syntax tree.
                    Span<byte> prefix = stackalloc byte[4096];
                    if (prefix.Slice(0, stream.Read(prefix)).IndexOf((byte)0) >= 0)
                        throw new InvalidDataException("Binary serialization is not supported.");
                    stream.Position = 0;
                    var parsed = UnityYamlFile.Read(stream);
                    var ext = Path.GetExtension(path).ToLowerInvariant();
                    if (ext is not (".yaml" or ".yml" or ".meta") &&
                        (parsed.Documents.Count == 0 || parsed.Documents[0].FileId == null))
                        throw new InvalidDataException("Missing Unity object header.");
                    return parsed;
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or DecoderFallbackException)
                {
                    diagnostics.Add($"{path}: {ex.Message}");
                    return null;
                }
            }
        }
    }
}
