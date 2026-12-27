// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum.Yaml;

namespace Unilacrum.ProjectTest;

internal sealed class ComponentStatistics
{
    internal sealed class Counter
    {
        public int Seen { get; private set; }
        public int VerifiedGeneric { get; private set; }
        public int Omitted { get; private set; }
        public int ImportFailed { get; private set; }
        public int Files { get; private set; }
        private string? lastFile;

        public void Add(string path, bool omitted, bool failed, bool verified)
        {
            Seen++;
            if (verified) VerifiedGeneric++;
            if (omitted) Omitted++;
            if (failed) ImportFailed++;
            if (path != lastFile) Files++;
            lastFile = path;
        }
    }

    private readonly Dictionary<int, Counter> classes = [];
    private readonly Dictionary<(string Guid, long FileId), string> aliases = [];
    private readonly Dictionary<string, string?> sources = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Counter> scripts = [];
    private readonly Dictionary<string, string> kinds = [];
    public Dictionary<string, int> ImportOutcomes { get; } = [];
    public Dictionary<int, Counter> Classes => classes;
    public object ScriptCounts => scripts.OrderByDescending(p => p.Value.Seen)
        .Select(p => new { Id = p.Key, Kind = kinds[p.Key], Counts = p.Value });
    public object LocalScripts => aliases.ToDictionary(p => p.Value, p => new
    {
        p.Key.Guid, p.Key.FileId, Path = sources.GetValueOrDefault(p.Key.Guid)
    });

    public void Register(string guid, string path)
    {
        if (!sources.TryAdd(guid, path)) sources[guid] = null;
    }

    private string Script(UnityDocument doc)
    {
        if (doc.Root is not YamlMapping root ||
            root.Values("MonoBehaviour").FirstOrDefault() is not YamlMapping behaviour ||
            behaviour.Values("m_Script").FirstOrDefault() is not YamlMapping script ||
            script.Values("guid").FirstOrDefault() is not YamlScalar guid ||
            script.Values("fileID").FirstOrDefault() is not YamlScalar file ||
            !long.TryParse(file.Value, out long id) || id == 0 ||
            guid.Value.Length != 32 || !guid.Value.All(Uri.IsHexDigit))
        {
            kinds["Unknown"] = "MissingOrInvalid";
            return "Unknown";
        }
        var key = (guid.Value.ToLowerInvariant(), id);
        if (aliases.TryGetValue(key, out var alias)) return alias;
        alias = $"S{aliases.Count + 1:D6}";
        aliases.Add(key, alias);
        var path = sources.GetValueOrDefault(key.Item1);
        kinds[alias] = path == null ? "Unresolved" :
            (path.StartsWith("Packages/", StringComparison.Ordinal) ? "Package" : "Asset") +
            (Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".cs" => "Source", ".dll" => "Assembly", _ => "Other"
            });
        return alias;
    }

    public void Record(UnityAsset asset, SceneImport? imported, string outcome, Report report,
        HashSet<long> verified)
    {
        ImportOutcomes[outcome] = ImportOutcomes.GetValueOrDefault(outcome) + 1;
        if (asset.Content == null) return;
        var losses = imported?.Omissions.ToLookup(x => x.Document);
        int document = 0;
        foreach (var doc in asset.Content.Documents)
        {
            document++;
            var entries = losses?[doc] ?? [];
            bool omitted = entries.Any(e => e.Kind is OmissionKind.Component or OmissionKind.Unattached or OmissionKind.Settings);
            if (doc.ClassId is not int cls) continue;
            if (!classes.TryGetValue(cls, out var counts)) classes.Add(cls, counts = new());
            bool matched = doc.FileId is long id && verified.Contains(id);
            counts.Add(asset.Path, omitted, imported == null, matched);
            string? script = null;
            if (cls == 114)
            {
                script = Script(doc);
                if (!scripts.TryGetValue(script, out var stats)) scripts.Add(script, stats = new());
                stats.Add(asset.Path, omitted, imported == null, matched);
            }
            foreach (var loss in entries)
            {
                var reason = loss.Kind switch
                {
                    OmissionKind.Settings => "シーン設定は共通モデルの対象外",
                    OmissionKind.Rendering => "描画リソースが未解決または形式が未対応",
                    OmissionKind.Component => "未対応コンポーネントを省略",
                    OmissionKind.Unattached => "未接続の文書を省略",
                    _ => "GameObject 属性を省略"
                };
                report.Issue("scene-import", loss.Kind.ToString(), asset.Path, reason, true,
                    document, before: doc.Root.Line, classId: cls, script: script);
            }
        }
    }
}
