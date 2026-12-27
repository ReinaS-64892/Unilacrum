// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Unilacrum.Yaml;

namespace Unilacrum.ProjectTest;

internal enum ProjectFormat { Yaml, JsonAsset, BinaryLightingData, Other }
internal enum CoverageLimit { YamlTooLarge, NulInPrefix, MissingHeader }

internal sealed class CoverageException(CoverageLimit limit) : NotSupportedException
{
    public CoverageLimit Limit { get; } = limit;
}

internal static class Tree
{
    public static readonly string[] Roots = ["Assets", "Packages", "ProjectSettings"];

    public static bool HasLink(string path)
    {
        for (DirectoryInfo? p = new DirectoryInfo(path); p != null; p = p.Parent)
            if (p.LinkTarget != null) return true;
        return false;
    }

    public static bool Excluded(string path)
    {
        var name = Path.GetFileName(path);
        return Path.GetExtension(name).ToLowerInvariant() is ".bundle" or ".assetbundle" or ".unity3d" ||
            (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
            (name.StartsWith("UnityEditor", StringComparison.OrdinalIgnoreCase) ||
             name.StartsWith("UnityEngine", StringComparison.OrdinalIgnoreCase)));
    }

    public static SortedDictionary<string, TreeEntry> Inventory(string root, Report report, bool countLinks)
    {
        var result = new SortedDictionary<string, TreeEntry>(StringComparer.Ordinal);
        var ancestors = new HashSet<string>(LinkOptions.Paths) { Path.TrimEndingDirectorySeparator(root) };

        void Visit(string path, string full)
        {
            void Skip(string code, string reason) => report.Issue("inventory", code, path, reason, true);
            bool followed = false;
            if (new FileInfo(full).LinkTarget is string target)
            {
                if (report.Links.Mode == LinkMode.Ignore || Excluded(path))
                {
                    if (countLinks) report.IgnoredLinks++;
                    Skip("Excluded", "リンクまたは対象外の配布物を除外");
                    return;
                }
                try
                {
                    if (report.Links.Mode == LinkMode.Preserve)
                    {
                        var stored = report.Links.Target(root, full, target);
                        result.Add(path, new(full, Directory.Exists(full), stored));
                        if (countLinks) report.PreservedLinks++;
                        return;
                    }
                    full = report.Links.Resolve(root, full);
                    if (!Path.Exists(full))
                    {
                        Skip("LinkMissing", "リンク先が存在しないかアクセスできない");
                        return;
                    }
                    followed = true;
                }
                catch (ArgumentException) { Skip("LinkPath", "正規化で意味が変わり得るリンク先"); return; }
                catch (UnauthorizedAccessException) { Skip("LinkOutside", "許可された範囲外のリンク"); return; }
                catch (InvalidDataException) { Skip("LinkCycle", "循環またはリンクの段数超過"); return; }
                catch (NotSupportedException) { Skip("Excluded", "対象外の配布物へのリンク"); return; }
                catch (IOException) { Skip("LinkRead", "リンク先を確認できない"); return; }
            }
            var attributes = File.GetAttributes(full);
            bool directory = attributes.HasFlag(FileAttributes.Directory);
            if (attributes.HasFlag(FileAttributes.ReparsePoint) || (!directory && (Excluded(path) || Excluded(full))))
            {
                Skip("Excluded", "リンクまたは対象外の配布物を除外");
                return;
            }
            full = Path.TrimEndingDirectorySeparator(full);
            if (directory && !ancestors.Add(full))
            {
                Skip("LinkCycle", "リンク先が祖先ディレクトリ");
                return;
            }
            if (followed && countLinks) report.FollowedLinks++;
            result.Add(path, new(full, directory));
            if (!directory) return;
            foreach (string child in Directory.EnumerateFileSystemEntries(full))
                Visit(path + "/" + Path.GetFileName(child), child);
            ancestors.Remove(full);
        }
        foreach (var directory in Roots)
        {
            var full = Path.Combine(root, directory);
            if (Directory.Exists(full) || new DirectoryInfo(full).LinkTarget != null) Visit(directory, full);
            else report.Issue("inventory", "MissingRoot", directory, "必須ディレクトリが存在しない", true);
        }
        if (!result.TryGetValue("ProjectSettings/ProjectVersion.txt", out var version) || version.Directory)
            report.Issue("inventory", "MissingVersion", "ProjectSettings/ProjectVersion.txt",
                "Unity バージョン情報が存在しない", true);
        return result;
    }

    public static UnityYamlFile ReadYaml(string path, Stream stream)
    {
        if (stream.Length > 128 * 1024 * 1024) throw new CoverageException(CoverageLimit.YamlTooLarge);
        Span<byte> prefix = stackalloc byte[4096];
        int count = stream.Read(prefix);
        stream.Position = 0;
        if (prefix[..count].Contains((byte)0)) throw new CoverageException(CoverageLimit.NulInPrefix);
        var file = UnityYamlFile.Read(stream);
        if (Path.GetExtension(path).ToLowerInvariant() is not (".meta" or ".yaml" or ".yml") &&
            (file.Documents.Count == 0 || file.Documents[0].FileId == null))
            throw new CoverageException(CoverageLimit.MissingHeader);
        return file;
    }

    public static ProjectFormat Detect(string path, Stream stream)
    {
        bool asset = Path.GetExtension(path).Equals(".asset", StringComparison.OrdinalIgnoreCase);
        if (!asset && UnityProject.IsYamlPath(path)) return ProjectFormat.Yaml;

        Span<byte> prefix = stackalloc byte[asset ? 4096 : 128];
        int count = stream.ReadAtLeast(prefix, prefix.Length, throwOnEndOfStream: false);
        stream.Position = 0;
        var text = prefix[..count];
        if (text.StartsWith("\uFEFF"u8)) text = text[3..];
        int start = 0;
        while (start < text.Length && text[start] is 9 or 10 or 13 or 32) start++;
        text = text[start..];
        if (text.StartsWith("%YAML"u8) || text.StartsWith("--- !u!"u8)) return ProjectFormat.Yaml;
        if (!asset) return ProjectFormat.Other;

        // A Unity YAML header takes priority even if a later byte is corrupt.
        // Do not infer a binary format for arbitrary damaged text assets.
        if (Path.GetFileName(path).Equals("LightingData.asset", StringComparison.OrdinalIgnoreCase) &&
            text.Contains((byte)0) && !text.StartsWith("#"u8))
            return ProjectFormat.BinaryLightingData;

        // Some ProjectSettings entries contain JSON despite the .asset suffix.
        // Require a complete valid container, never just a leading brace.
        if (stream.Length <= 128 * 1024 * 1024 && (text.StartsWith("{"u8) || text.StartsWith("["u8)))
        {
            try
            {
                using var json = JsonDocument.Parse(stream);
                if (json.RootElement.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    return ProjectFormat.JsonAsset;
            }
            catch (JsonException) { /* Leave unrecognized text to the YAML diagnostics. */ }
            finally { stream.Position = 0; }
        }
        return ProjectFormat.Yaml;
    }
}
