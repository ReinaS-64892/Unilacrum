// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.CodeAnalysis.CSharp;
using Semver;

namespace Unilacrum.Analysis;

internal sealed class PackageCatalog(ProjectFiles project)
{
    private readonly Dictionary<string, PackageVersion> packages = new(StringComparer.Ordinal);
    private readonly HashSet<PackageDependency> requirements = [];
    private readonly HashSet<string> ambiguous = [];
    private readonly JsonDocumentOptions jsonOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    public HashSet<string> VrchatRoots { get; } = new(StringComparer.Ordinal);
    public PackageVersion[] Packages => packages.Values.OrderBy(p => p.Name).ToArray();
    public PackageDependency[] Dependencies => requirements.OrderBy(r => r.Owner, StringComparer.Ordinal)
        .ThenBy(r => r.Name, StringComparer.Ordinal).ThenBy(r => r.Requirement, StringComparer.Ordinal).ToArray();

    public void Load(IEnumerable<string> embedded)
    {
        // Process all roots before checking edges. Cyclic and shared transitive
        // dependencies are checked once per declaration, without recursive traversal.
        ReadJson("Packages/manifest.json", doc => Requirements("manifest", doc, "dependencies", true));
        ReadJson("Packages/packages-lock.json", doc => Locked(doc, "dependencies", PackageSource.UpmLock));
        ReadJson("Packages/vpm-manifest.json", doc =>
        {
            Requirements("vpm-manifest", doc, "dependencies", true);
            Locked(doc, "locked", PackageSource.VpmLock);
        });
        foreach (var path in embedded.Order(StringComparer.Ordinal))
            ReadJson(path, doc =>
            {
                var name = Text(doc, "name");
                if (string.IsNullOrWhiteSpace(name)) { project.Issues.Add(new("InvalidPackageManifest", path)); return; }
                if (name is "com.vrchat.base" or "com.vrchat.avatars" or "com.vrchat.worlds")
                    VrchatRoots.Add(path[..^"package.json".Length]);
                Register(name, Text(doc, "version"), PackageSource.Embedded);
                Requirements(name, doc, "dependencies");
                Requirements(name, doc, "vpmDependencies");
            });

        foreach (var edge in Dependencies)
        {
            if (!packages.TryGetValue(edge.Name, out var entry))
            {
                project.Issues.Add(new("UnresolvedPackage", edge.Owner + "/" + edge.Name));
                continue;
            }
            if (VersionRules.Package(entry.Version) is not { } version || edge.Requirement.Length == 0) continue;
            if (SemVersionRange.TryParseNpm(edge.Requirement, out var range) && !range.Contains(version))
                project.Issues.Add(new("PackageRequirementMismatch", edge.Owner + "/" + edge.Name));
        }
    }

    private void ReadJson(string path, Action<JsonElement> read)
    {
        if (project.OptionalFile(path) is not { } text) return;
        try
        {
            using var doc = JsonDocument.Parse(text, jsonOptions);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
            read(doc.RootElement);
        }
        catch (JsonException) { project.Issues.Add(new("InvalidPackageManifest", path)); }
    }

    private static string? Text(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? Version(JsonElement item) =>
        item.ValueKind == JsonValueKind.String ? item.GetString() : Text(item, "version");

    private void Requirements(string owner, JsonElement doc, string key, bool direct = false)
    {
        if (!doc.TryGetProperty(key, out var deps) || deps.ValueKind != JsonValueKind.Object) return;
        foreach (var dep in deps.EnumerateObject())
        {
            var request = Version(dep.Value) ?? "";
            // URLs and paths can contain credentials. Keep only version constraints.
            var constraint = SemVersionRange.TryParseNpm(request, out _) ? request : "";
            requirements.Add(new(owner, dep.Name, constraint));
            if (direct && VersionRules.Package(request) != null) Register(dep.Name, request, PackageSource.Manifest);
        }
    }

    private void Locked(JsonElement doc, string key, PackageSource source)
    {
        if (!doc.TryGetProperty(key, out var deps) || deps.ValueKind != JsonValueKind.Object) return;
        foreach (var dep in deps.EnumerateObject())
        {
            Register(dep.Name, Version(dep.Value), source);
            if (dep.Value.ValueKind == JsonValueKind.Object) Requirements(dep.Name, dep.Value, "dependencies");
        }
    }

    private void Register(string name, string? raw, PackageSource source)
    {
        string? version = VersionRules.Package(raw)?.ToString();
        if (packages.TryGetValue(name, out var prior))
        {
            if (prior.Source > source) return;
            if (source == prior.Source && prior.Version != version)
            {
                ambiguous.Add(name);
                project.Issues.Add(new("AmbiguousPackageVersion", name));
            }
            if (source > prior.Source)
            {
                ambiguous.Remove(name);
                // The chosen package supplies its own dependency declarations.
                if (prior.Source is PackageSource.UpmLock or PackageSource.VpmLock)
                    requirements.RemoveWhere(edge => edge.Owner == name);
            }
            if (prior.Source is PackageSource.UpmLock or PackageSource.VpmLock &&
                prior.Version != null && version != null && prior.Version != version)
                project.Issues.Add(new("PackageLockMismatch", name));
        }
        packages[name] = new(name, ambiguous.Contains(name) ? null : version, source);
    }

    public string[] Symbols(JsonElement def, string path)
    {
        if (!def.TryGetProperty("versionDefines", out var entries) || entries.ValueKind != JsonValueKind.Array) return [];
        HashSet<string> symbols = new(StringComparer.Ordinal);
        foreach (var entry in entries.EnumerateArray())
        {
            var symbol = Text(entry, "define");
            var name = Text(entry, "name");
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(symbol) || !SyntaxFacts.IsValidIdentifier(symbol))
            {
                project.Issues.Add(new("InvalidVersionDefine", path));
                continue;
            }
            var expression = Text(entry, "expression") ?? "";
            bool editor = name == "Unity";
            if (!editor && !packages.ContainsKey(name)) continue;
            if (expression.Length == 0 && !editor) { symbols.Add(symbol); continue; }
            var actual = editor ? project.EditorVersion : VersionRules.Package(packages[name].Version);
            if (actual == null) { project.Issues.Add(new("UnknownPackageVersion", path + "/" + name)); continue; }
            var matches = VersionRules.Matches(actual, expression, editor);
            if (matches == true) symbols.Add(symbol);
            if (matches == null) project.Issues.Add(new("InvalidVersionExpression", path + "/" + name));
        }
        return symbols.Order(StringComparer.Ordinal).ToArray();
    }
}
