using System.Security.Cryptography;
using Unilacrum.Yaml;
using Unilacrum.ProjectTest.Wire;

namespace Unilacrum.ProjectTest;

internal sealed class ProjectComparison(Report report)
{
    // Map identities on each side independently. A changed ID must still point to
    // the same file and document. IDs outside the inventory are compared literally.
    sealed class Identities
    {
        public readonly Dictionary<string, string> Guids = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<(string, long), int> Documents = new();
        public string? Resolve(string? guid, string local) =>
            guid == null || guid == "00000000000000000000000000000000" ? local : Guids.GetValueOrDefault(guid);
    }

    readonly Identities left = new(), right = new();

    public void Compare(string original, string restored, ProjectManifest? packed)
    {
        var baseline = packed?.Entries.ToDictionary(e => e.Path);
        var before = Tree.Inventory(original, report);
        var after = Tree.Inventory(restored, report);
        var trees = new List<string>();
        foreach (var path in before.Keys.Union(after.Keys))
        {
            report.Id(path);
            if (baseline != null && !baseline.ContainsKey(path) && before.ContainsKey(path))
                report.Issue("inventory", "SourceAdded", path, "格納後に元側へ追加されたため再検査が必要", true);
            else if (baseline != null && baseline.ContainsKey(path) && !before.ContainsKey(path))
                report.Issue("inventory", "SourceRemoved", path, "格納後に元側から消失したため再検査が必要", true);
            else if (!before.TryGetValue(path, out bool a))
                report.Issue("inventory", "Extra", path, "復元側にのみ存在");
            else if (!after.TryGetValue(path, out bool b))
                report.Issue("inventory", "Missing", path, "復元側で欠落");
            else if (a != b) report.Issue("inventory", "FileKind", path, "ファイルとディレクトリの違い");
            else if (a) report.Directories++;
            else
            {
                string stage = "open-original";
                try
                {
                    using var first = File.OpenRead(Path.Combine(original, path));
                    stage = "open-restored";
                    using var second = File.OpenRead(Path.Combine(restored, path));
                    stage = "detect-format";
                    if (Tree.IsYaml(path, first) || Tree.IsYaml(path, second))
                    {
                        try
                        {
                            Register(left, path, Tree.ReadYaml(path, first));
                            Register(right, path, Tree.ReadYaml(path, second));
                            trees.Add(path);
                            continue;
                        }
                        catch (Exception ex) when (ex is not OutOfMemoryException)
                        {
                            report.Error("index", path, ex);
                            first.Position = second.Position = 0;
                        }
                    }
                    stage = "hash-original";
                    var originalHash = SHA256.HashData(first);
                    stage = "hash-restored";
                    var restoredHash = SHA256.HashData(second);
                    if (!originalHash.SequenceEqual(restoredHash))
                    {
                        var entry = baseline?.GetValueOrDefault(path);
                        if (entry != null && entry.Encoding is FileEntry.Types.Encoding.Opaque or FileEntry.Types.Encoding.Fallback &&
                            entry.Sha256.Span.SequenceEqual(restoredHash))
                            report.Issue("bytes", "SourceChanged", path, "復元側は格納時と一致。元側が変更された", true);
                        else
                            report.Issue("bytes", first.Length != second.Length ? "Length" : "Content",
                                path, first.Length != second.Length ? "ファイル長が異なる" : "同じ長さでバイト列が異なる");
                    }
                    report.ByteFiles++;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { report.Error(stage, path, ex); }
            }
        }
        // Keep only the ID tables and one pair of syntax trees in memory.
        foreach (string path in trees)
        {
            string stage = "compare-original";
            try
            {
                using var first = File.OpenRead(Path.Combine(original, path));
                var a = Tree.ReadYaml(path, first);
                stage = "compare-restored";
                using var second = File.OpenRead(Path.Combine(restored, path));
                var b = Tree.ReadYaml(path, second);
                stage = "compare";
                CompareFile(path, a, b);
                report.YamlFiles++;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { report.Error(stage, path, ex); }
        }
    }

    void Register(Identities ids, string path, UnityYamlFile file)
    {
        if (path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
        {
            var asset = new UnityAsset(path[..^5], null, file);
            if (ids == left && report.CheckScenes) report.Components.Register(asset.Guid!, asset.Path);
            if (!ids.Guids.TryAdd(asset.Guid!, asset.Path))
                report.Issue("index", "DuplicateGuid", path, "GUID 重複により参照先を特定できない", true);
        }
        for (int i = 0; i < file.Documents.Count; i++)
            if (file.Documents[i].FileId is long id) ids.Documents.Add((path, id), i);
    }

    void CompareFile(string path, UnityYamlFile first, UnityYamlFile second)
    {
        if (first.Documents.Count != second.Documents.Count)
            report.Issue("yaml", "DocumentCount", path, "文書数の違い");
        for (int i = 0; i < Math.Min(first.Documents.Count, second.Documents.Count); i++)
        {
            var a = first.Documents[i];
            var b = second.Documents[i];
            if (a.ClassId != b.ClassId || a.Stripped != b.Stripped || a.FileId.HasValue != b.FileId.HasValue)
                report.Issue("yaml", "Header", path, "クラス、文書順、stripped 属性の違い", document: i + 1);
            else if (a.FileId != b.FileId) report.RemappedIds++;
            Visit(path, i + 1, "$", a.Root, b.Root);
        }
    }

    static string? Scalar(YamlMapping map, string key) =>
        map.Values(key).FirstOrDefault() is YamlScalar s ? s.Value : null;

    bool SameTarget(string path, string? ga, string? gb, string va, string vb)
    {
        var ta = left.Resolve(ga, path);
        var tb = right.Resolve(gb, path);
        if (ta == null || tb == null)
            return string.Equals(ga, gb, StringComparison.OrdinalIgnoreCase) && va == vb;
        if (ta != tb || !long.TryParse(va, out var a) || !long.TryParse(vb, out var b)) return false;
        bool foundA = left.Documents.TryGetValue((ta, a), out var da);
        bool foundB = right.Documents.TryGetValue((tb, b), out var db);
        return foundA && foundB ? da == db : !foundA && !foundB && a == b;
    }

    void Visit(string path, int doc, string pos, YamlNode a, YamlNode b, bool isKey = false)
    {
        void Diff(string code, string reason) =>
            report.Issue("yaml", code, path, reason, false, doc, pos, a.Line, b.Line);
        if (a.GetType() != b.GetType() || a.Tag != b.Tag)
        {
            Diff("NodeKind", "ノード種別またはタグの違い");
            return;
        }
        if (a is YamlScalar x && b is YamlScalar y)
        {
            if (x.Value != y.Value) Diff(isKey ? "Key" : "Value", isKey ? "キーまたは順序の違い" : "スカラー値の違い");
            return;
        }
        if (a is YamlSequence s && b is YamlSequence t)
        {
            if (s.Items.Count != t.Items.Count) Diff("SequenceCount", "配列の要素数の違い");
            for (int i = 0; i < Math.Min(s.Items.Count, t.Items.Count); i++)
                Visit(path, doc, $"{pos}[{i}]", s.Items[i], t.Items[i]);
            return;
        }
        var m = (YamlMapping)a;
        var n = (YamlMapping)b;
        if (m.Entries.Count != n.Entries.Count) Diff("FieldCount", "フィールド数の違い");
        var ga = Scalar(m, "guid");
        var gb = Scalar(n, "guid");
        var fa = Scalar(m, "fileID");
        var fb = Scalar(n, "fileID");
        bool pointer = fa != null && fb != null &&
            m.Entries.All(e => e.Key is YamlScalar { Value: "fileID" or "guid" or "type" }) &&
            m.Values("fileID").Count() == 1 && n.Values("fileID").Count() == 1 &&
            m.Values("guid").Count() <= 1 && n.Values("guid").Count() <= 1;
        if (pointer)
        {
            report.References++;
            if (!SameTarget(path, ga, gb, fa!, fb!)) Diff("ReferenceTarget", "参照先の変更、未解決化または識別子の不整合");
            else if (ga != gb || fa != fb) report.RemappedIds++;
        }
        for (int i = 0; i < Math.Min(m.Entries.Count, n.Entries.Count); i++)
        {
            var (ka, va) = m.Entries[i];
            var (kb, vb) = n.Entries[i];
            Visit(path, doc, $"{pos}.k{i}", ka, kb, isKey: true);
            if (ka is YamlScalar key && kb is YamlScalar other && key.Value == other.Value &&
                va is YamlScalar sa && vb is YamlScalar sb && sa.Tag == sb.Tag)
            {
                if (pointer && key.Value is "guid" or "fileID") continue;
                if (key.Value == "guid" && left.Guids.TryGetValue(sa.Value, out var asset) &&
                    right.Guids.GetValueOrDefault(sb.Value) == asset)
                {
                    if (sa.Value != sb.Value) report.RemappedIds++;
                    continue;
                }
                if (key.Value == "mainObjectFileID" && path.EndsWith(".meta") &&
                    SameTarget(path[..^5], null, null, sa.Value, sb.Value)) continue;
            }
            // Property names can contain project-specific data. Only emit fixed public fields.
            var label = ka is YamlScalar k && k.Value is "m_GameObject" or "m_Name" or "m_Father" or
                "m_Children" or "m_Component" or "m_Roots" or "m_LocalPosition" or "m_LocalScale" or
                "m_LocalRotation" or "m_Materials" or "m_Mesh" or "m_Script" or "m_Enabled" or
                "m_IsActive" or "m_Layer" or "m_Shader" or "m_SourcePrefab" or "m_PrefabInstance"
                ? k.Value : $"v{i}";
            Visit(path, doc, $"{pos}.{label}", va, vb);
        }
    }
}
