using Unilacrum.Yaml;

namespace Unilacrum.ProjectTest;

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

    public static SortedDictionary<string, bool> Inventory(string root, Report report)
    {
        var result = new SortedDictionary<string, bool>(StringComparer.Ordinal);
        void Visit(string path)
        {
            var full = Path.Combine(root, path);
            var attributes = File.GetAttributes(full);
            bool directory = attributes.HasFlag(FileAttributes.Directory);
            if (attributes.HasFlag(FileAttributes.ReparsePoint) || (!directory && Excluded(path)))
            {
                report.Issue("inventory", "Excluded", path, "リンクまたは対象外の配布物を除外", true);
                return;
            }
            result.Add(path, directory);
            if (directory)
                foreach (string child in Directory.EnumerateFileSystemEntries(full))
                    Visit(path + "/" + Path.GetFileName(child));
        }
        foreach (var directory in Roots)
        {
            if (Directory.Exists(Path.Combine(root, directory))) Visit(directory);
            else report.Issue("inventory", "MissingRoot", directory, "必須ディレクトリが存在しない", true);
        }
        if (!result.TryGetValue("ProjectSettings/ProjectVersion.txt", out var isDir) || isDir)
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

    public static bool IsYaml(string path, Stream stream)
    {
        if (UnityProject.IsYamlPath(path)) return true;
        // Also cover text-serialized Unity formats not yet in the extension table.
        if (Path.GetExtension(path).ToLowerInvariant() is not (".lighting" or ".spriteatlas" or ".rendertexture"
            or ".cubemap" or ".guiskin" or ".terrainlayer" or ".mixer" or ".preset" or ".flare" or ".fontsettings"))
            return false;
        Span<byte> prefix = stackalloc byte[16];
        int count = stream.Read(prefix);
        stream.Position = 0;
        return prefix[..count].IndexOf("%YAML"u8) >= 0;
    }
}
