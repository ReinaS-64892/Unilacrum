// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;

namespace Unilacrum.Analysis;

internal sealed class SourceGroup(string name)
{
    public string Name { get; } = name;
    public List<string> Files { get; } = [];
    public string[] VersionDefines = [];
    public string[] References = [];
    public string[] Plugins = [];
    public bool AutoReferenced = true, OverrideReferences, NoEngineReferences;
    public bool Enabled = true;
}

internal sealed class ProjectFiles
{
    public readonly string Root;
    public readonly Dictionary<string, SourceGroup> Groups = new(StringComparer.Ordinal);
    public readonly HashSet<string> Defines = new(StringComparer.Ordinal);
    public readonly List<AnalysisIssue> Issues = [];
    private readonly HashSet<string> files = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> assemblyGuids = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> folders = new(StringComparer.Ordinal);
    private readonly string platform;
    public readonly Semver.SemVersion? EditorVersion;
    private readonly PackageCatalog catalog;

    public CompilationEnvironment Environment => new(catalog.Packages, catalog.Dependencies,
        Defines.Order(StringComparer.Ordinal).ToArray(),
        Groups.Values.Select(g => new AssemblyConditions(g.Name, g.Enabled, g.VersionDefines)).ToArray());

    public ProjectFiles(string root, AnalysisOptions options)
    {
        Root = Path.GetFullPath(root);
        platform = options.Platform;
        if (!Directory.Exists(Path.Combine(Root, "Assets"))) throw new DirectoryNotFoundException("Expected Assets.");
        Defines.UnionWith(options.Defines);
        EditorVersion = ProjectSymbols.Load(this, options);
        var embedded = new List<string>();
        if (Defines.Any(d => !SyntaxFacts.IsValidIdentifier(d))) throw new ArgumentException("Invalid define.");
        foreach (var folder in new[] { "Assets", "Packages" })
        {
            var dir = Path.Combine(Root, folder);
            if (!Directory.Exists(dir) || File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint)) continue;
            var enumeration = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden };
            foreach (var file in Directory.EnumerateFiles(dir, "*", enumeration))
            {
                var path = Path.GetRelativePath(Root, file).Replace('\\', '/');
                var parts = path.Split('/');
                if (parts.Any(p => p.EndsWith('~') || p.StartsWith('.'))) continue;
                if (folder == "Packages" && parts.Length == 3 && parts[2] == "package.json") embedded.Add(path);
                if (path.StartsWith("Packages/com.unity.", StringComparison.OrdinalIgnoreCase)) continue;
                if (Path.GetExtension(file).ToLowerInvariant() is ".cs" or ".meta" or ".asmdef" or ".asmref" or ".dll")
                    files.Add(path);
            }
        }

        catalog = new(this);
        catalog.Load(embedded);
        Groups["Assembly-CSharp"] = new("Assembly-CSharp");
        Groups["Assembly-CSharp-Editor"] = new("Assembly-CSharp-Editor") { Enabled = platform == "Editor" };
        foreach (var file in files.Where(f => f.EndsWith(".asmdef")).Order())
        {
            using var json = JsonDocument.Parse(Read(file));
            var def = json.RootElement;
            var name = def.GetProperty("name").GetString()!;
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("Empty assembly name.");
            string[] Array(string key) => def.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray().Select(v => v.GetString()!).ToArray() : [];
            bool Flag(string key, bool fallback = false) => def.TryGetProperty(key, out var f) ? f.GetBoolean() : fallback;
            var include = Array("includePlatforms");
            var symbols = catalog.Symbols(def, file);
            var group = new SourceGroup(name)
            {
                VersionDefines = symbols,
                References = Array("references"), Plugins = Array("precompiledReferences"),
                AutoReferenced = Flag("autoReferenced", true), OverrideReferences = Flag("overrideReferences"),
                NoEngineReferences = Flag("noEngineReferences"),
                Enabled = !ExternalAssembly.Reserved(name) && (include.Length == 0 || include.Contains(platform)) &&
                    !Array("excludePlatforms").Contains(platform) && Array("defineConstraints").All(c => Condition(c, symbols))
            };
            if (!Groups.TryAdd(name, group)) throw new InvalidDataException("Duplicate assembly definition.");
            folders.Add(Path.GetDirectoryName(file)!, name);
            if (Guid(file) is string guid) assemblyGuids.Add(guid, name);
        }
        foreach (var file in files.Where(f => f.EndsWith(".asmref")).Order())
        {
            using var json = JsonDocument.Parse(Read(file));
            folders.Add(Path.GetDirectoryName(file)!, Resolve(json.RootElement.GetProperty("reference").GetString()!));
        }
        foreach (var file in files.Where(f => f.EndsWith(".cs")).Order())
        {
            var folder = Path.GetDirectoryName(file);
            while (folder != null && !folders.ContainsKey(folder)) folder = Path.GetDirectoryName(folder);
            var group = folder == null ? (file.Split('/').Contains("Editor") ?
                "Assembly-CSharp-Editor" : "Assembly-CSharp") : folders[folder];
            if (Groups.TryGetValue(group, out var g)) g.Files.Add(file);
            else Issues.Add(new("MissingAssemblyReference", file));
        }
    }

    private bool Condition(string expression, string[] local)
    {
        bool Defined(string symbol) => Defines.Contains(symbol) || local.Contains(symbol);
        return expression.Split("||", StringSplitOptions.TrimEntries)
            .Any(term => term.StartsWith('!') ? !Defined(term[1..].Trim()) : Defined(term));
    }

    // Only fixed project paths or previously enumerated entries. Never follow a file:
    // URI from a manifest or a linked settings directory.
    public string? OptionalFile(string relative)
    {
        var path = Root;
        foreach (var segment in relative.Split('/'))
        {
            path = Path.Combine(path, segment);
            if (!Path.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;
        }
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    public string Resolve(string reference) => reference.StartsWith("GUID:", StringComparison.OrdinalIgnoreCase)
        ? assemblyGuids.GetValueOrDefault(reference[5..], reference) : reference;

    public string Read(string path) => File.ReadAllText(Path.Combine(Root, path));

    public string? Guid(string path)
    {
        if (!files.Contains(path + ".meta")) return null;
        var match = Regex.Match(Read(path + ".meta"), @"(?m)^guid:[ \t]*([0-9A-Fa-f]{32})[ \t]*\r?$");
        return match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
    }

    public IEnumerable<string> Plugins => files.Where(p => p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
        && !ExternalAssembly.Reserved(Path.GetFileNameWithoutExtension(p)));

    public IEnumerable<string> VrchatPluginFolders =>
        catalog.VrchatRoots.Select(root => root + "Runtime/VRCSDK/Plugins");

    public string PluginDirectory(string path)
    {
        var relative = Path.GetRelativePath(Root, Path.GetFullPath(path, Root)).Replace('\\', '/').TrimEnd('/');
        if (!Plugins.Any(p => p[..p.LastIndexOf('/')] == relative))
            throw new InvalidDataException("Expected a project directory with external plugins.");
        return relative;
    }

    public string Plugin(string path)
    {
        var relative = Path.GetRelativePath(Root, Path.GetFullPath(path, Root)).Replace('\\', '/');
        if (!files.Contains(relative) || !relative.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected an explicit external DLL in Assets or Packages.");
        return relative;
    }
}
