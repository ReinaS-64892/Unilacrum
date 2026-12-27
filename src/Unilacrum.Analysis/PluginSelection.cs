// SPDX-License-Identifier: AGPL-3.0-or-later
namespace Unilacrum.Analysis;

// Resolve only names in the project's inventory. An assembly reference is never
// interpreted as a path. Search directories are explicit and non-recursive.
internal sealed class PluginSelection(ProjectFiles project) : IDisposable
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private readonly Dictionary<string, PluginSource> sources = new(Names);
    private readonly HashSet<string> loadedPaths = new(StringComparer.Ordinal);
    public Dictionary<string, ExternalAssembly> Plugins { get; } = new(Names);

    private static bool SdkFile(string name, bool editor) => name switch
    {
        "VRCSDKBase" or "VRCSDK3A" or "VRCSDK3" or "VRCSDK3W" or "VRC.Dynamics" or
        "VRC.SDK3.Dynamics.Constraint" or "VRC.SDK3.Dynamics.Contact" or "VRC.SDK3.Dynamics.PhysBone" or
        "VRC.Core.Isolated" or "VRC.Primitives" or "VRC.Primitives.UniTask" or "VRC.Utility" => true,
        "VRCCore-Editor" => editor,
        "VRCCore-Standalone" => !editor,
        _ => false
    };

    public void Load(AnalysisOptions options)
    {
        foreach (var path in options.ExternalDlls.Select(project.Plugin).Distinct())
            Add(path, PluginSource.Explicit);
        var folders = options.DllSearchDirectories.Select(project.PluginDirectory).ToHashSet(StringComparer.Ordinal);
        if (options.IncludeVrchatSdk)
        {
            var sdk = project.VrchatPluginFolders.ToHashSet(StringComparer.Ordinal);
            var roots = project.Plugins.Where(path => sdk.Contains(Parent(path)) &&
                SdkFile(Path.GetFileNameWithoutExtension(path), options.Platform == "Editor")).Order(StringComparer.Ordinal).ToArray();
            if (roots.Length == 0) project.Issues.Add(new("VrchatSdkNotFound", null));
            foreach (var group in roots.GroupBy(p => Path.GetFileNameWithoutExtension(p), Names))
            {
                if (Plugins.ContainsKey(group.Key)) continue;
                if (group.Count() != 1)
                {
                    project.Issues.Add(new("AmbiguousSdkPlugin", group.Key));
                    continue;
                }
                Add(group.Single(), PluginSource.VrchatSdk, group.Key);
            }
        }

        var candidates = project.Plugins.Where(p => folders.Contains(Parent(p)))
            .ToLookup(p => Path.GetFileNameWithoutExtension(p), Names);
        var pending = new Queue<ExternalAssembly>(Plugins.Values);
        var attempted = new HashSet<string>(Names);
        while (pending.TryDequeue(out var plugin))
        {
            foreach (var name in ExternalReferences(plugin))
            {
                if (Plugins.ContainsKey(name) || !attempted.Add(name)) continue;
                var paths = candidates[name].Take(2).ToArray();
                if (paths.Length > 1) project.Issues.Add(new("AmbiguousPluginDependency", name));
                if (paths.Length == 1 && Add(paths[0], PluginSource.Dependency, name) is { } added)
                    pending.Enqueue(added);
            }
        }
    }

    private static string Parent(string path) => path[..path.LastIndexOf('/')];

    private ExternalAssembly? Add(string path, PluginSource source, string? expected = null)
    {
        if (!loadedPaths.Add(path)) return null;
        ExternalAssembly plugin;
        try { plugin = new ExternalAssembly(project.Root, path); }
        catch (Exception ex) when (source != PluginSource.Explicit && ex is BadImageFormatException or InvalidDataException)
        {
            project.Issues.Add(new("InvalidPluginMetadata", path));
            return null;
        }
        if (expected != null && !Names.Equals(expected, plugin.Name))
        {
            plugin.Dispose();
            project.Issues.Add(new("PluginIdentityMismatch", path));
            return null;
        }
        if (project.Groups.ContainsKey(plugin.Name) || !Plugins.TryAdd(plugin.Name, plugin))
        {
            plugin.Dispose();
            throw new InvalidDataException("Duplicate external assembly name.");
        }
        sources.Add(plugin.Name, source);
        return plugin;
    }

    // Do not probe for framework or engine dependencies in plugin directories.
    private IEnumerable<string> ExternalReferences(ExternalAssembly plugin) =>
        plugin.References.Where(name => !ExternalAssembly.Reserved(name) &&
            !(project.Groups.TryGetValue(name, out var group) && group.Enabled && group.Files.Count > 0) &&
            name is not ("mscorlib" or "netstandard" or "System" or "Microsoft.CSharp" or "Microsoft.Win32.Registry") &&
            !name.StartsWith("System.", StringComparison.OrdinalIgnoreCase));

    public PluginInfo[] Describe()
    {
        var result = new List<PluginInfo>();
        foreach (var plugin in Plugins.Values)
        {
            var missing = ExternalReferences(plugin).Where(n => !Plugins.ContainsKey(n)).ToArray();
            foreach (var name in missing)
                project.Issues.Add(new("MissingPluginDependency", plugin.Name + "/" + name));
            result.Add(new(plugin.Path, plugin.Name, plugin.Version.ToString(), sources[plugin.Name],
                plugin.References, missing));
        }
        return result.ToArray();
    }

    public void Dispose()
    {
        foreach (var plugin in Plugins.Values) plugin.Dispose();
    }
}
