// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Unilacrum.Analysis;

if (args.Length < 2)
    return Usage();

try
{
    var plugins = new List<string>();
    var dllDirectories = new List<string>();
    var defines = new List<string>();
    string? scripts = null;
    var bindings = new List<string>();
    string platform = "Editor", editorTarget = "Standalone";
    bool scenes = false, vrchat = false;
    for (int i = 2; i < args.Length; i++)
    {
        var option = args[i];
        if (option == "--vrchat-sdk") { vrchat = true; continue; }
        if (option == "--scenes") { scenes = true; continue; }
        if (++i >= args.Length) return Usage();
        var value = args[i];
        switch (option)
        {
            case "--define": defines.Add(value); break;
            case "--dll-dir": dllDirectories.Add(value); break;
            case "--dll": plugins.Add(value); break;
            case "--editor-target": editorTarget = value; break;
            case "--platform": platform = value; break;
            case "--scripts": scripts = value; break;
            case "--bindings": bindings.Add(value); break;
            default: return Usage();
        }
    }

    var root = Path.GetFullPath(args[0]);
    var output = Path.GetFullPath(args[1]);
    var relative = Path.GetRelativePath(root, output);
    if (Path.Exists(output) || (!Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar)))
        return Usage();
    var analysis = MonoBehaviourAnalyzer.AnalyzeProject(root, new()
    {
        IncludeVrchatSdk = vrchat, DllSearchDirectories = dllDirectories,
        Defines = defines, ExternalDlls = plugins, Platform = platform, EditorTarget = editorTarget
    });
    var json = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    var mapping = bindings.SelectMany(path =>
        JsonSerializer.Deserialize<BindingFile>(File.ReadAllText(path), json)?.Bindings ?? throw new JsonException());
    var assets = scenes ? Unilacrum.Yaml.UnityProject.Scan(root) : null;
    var index = new ScriptIndex(analysis, mapping, assets != null
        ? BehaviourChecks.Identifiers(assets) : []);
    var inputs = scripts == null ? new Dictionary<string, Script>() :
        JsonSerializer.Deserialize<Dictionary<string, Script>>(File.ReadAllText(scripts), json) ?? throw new JsonException();
    var selected = analysis.Plugins.Select(p => Path.GetFullPath(p.Path, root))
        .ToHashSet(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    var matches = new List<Matched>();
    foreach (var (alias, script) in inputs)
    {
        if (!Regex.IsMatch(alias, @"\AS[0-9]{6,10}\z") || !Regex.IsMatch(script.Guid, @"\A[a-fA-F0-9]{32}\z"))
            throw new JsonException();
        var match = index.Resolve(script.Guid, script.FileId);
        var status = match.Status.ToString();
        if (match.Component == null && script.Path?.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) == true &&
            !selected.Contains(Path.GetFullPath(script.Path, root)))
            status = "PluginNotSelected";
        matches.Add(new(alias, status, match.Component?.Assembly, match.Component?.Name, script.Path));
    }

    var local = Path.Combine(output, "private");
    if (OperatingSystem.IsWindows()) Directory.CreateDirectory(local);
    else Directory.CreateDirectory(local, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    var fields = analysis.Components.SelectMany(c => c.Fields).ToArray();
    // No paths, identifiers, compiler messages, field names, raw code or DLL bytes.
    var summary = new
    {
        FormatVersion = 1,
        SceneChecks = assets != null ? BehaviourChecks.Run(assets, local, index, inputs, json) : null,
        PluginCount = analysis.Plugins.Length,
        PluginSources = analysis.Plugins.GroupBy(p => p.Source).ToDictionary(g => g.Key, g => g.Count()),
        PackageCount = analysis.Environment.Packages.Length,
        DependencyCount = analysis.Environment.Dependencies.Length,
        VersionDefineCount = analysis.Environment.Assemblies.Sum(a => a.VersionDefines.Length),
        DisabledAssemblies = analysis.Environment.Assemblies.Count(a => !a.Enabled),
        SourceComponents = analysis.Components.Count(c => c.Origin == Origin.Source),
        MetadataComponents = analysis.Components.Count(c => c.Origin == Origin.Metadata),
        DataTypes = analysis.DataTypes.Length,
        Fields = fields.Length,
        FieldKinds = fields.GroupBy(f => f.Kind).ToDictionary(g => g.Key, g => g.Count()),
        FieldsWithFormerNames = fields.Count(f => f.FormerNames.Length > 0),
        Issues = analysis.Issues.GroupBy(i => i.Code).ToDictionary(g => g.Key, g => g.Sum(x => x.Count)),
        ScriptMatches = matches.Select(m => new { m.Id, m.Status })
    };
    File.WriteAllText(Path.Combine(local, "schema.json"), JsonSerializer.Serialize(analysis, json));
    File.WriteAllText(Path.Combine(local, "matches.json"), JsonSerializer.Serialize(matches, json));
    var share = Directory.CreateDirectory(Path.Combine(output, "share")).FullName;
    File.WriteAllText(Path.Combine(share, "report.json"), JsonSerializer.Serialize(summary, json));
    Console.WriteLine($"Components: {analysis.Components.Length}, fields: {fields.Length}, issues: {analysis.Issues.Sum(i => i.Count)}. Share only share/report.json.");
    return 0;
}
catch (Exception ex) when (ex is not OutOfMemoryException)
{
    Console.Error.WriteLine(ex switch
    {
        BadImageFormatException => "Invalid or unmanaged plugin.",
        JsonException => "Invalid input JSON or script mapping.",
        IOException or UnauthorizedAccessException => "Could not access project or output files.",
        _ => "Analysis failed. Check assembly definitions, plugin selection and input options."
    });
    return 2;
}

static int Usage()
{
    Console.Error.WriteLine("TypeReport PROJECT NEW_OUTPUT [--scenes] [--vrchat-sdk] [--dll RELATIVE_PATH] [--dll-dir DIRECTORY] [--define SYMBOL] [--platform Editor] [--editor-target Standalone] [--scripts private/scripts.json] [--bindings bindings.json]...");
    return 2;
}

internal sealed record Script(string Guid, long FileId, string? Path);
internal sealed record BindingFile(ScriptBinding[] Bindings);
internal sealed record Matched(string Id, string Status, string? Assembly, string? Name, string? Path);
