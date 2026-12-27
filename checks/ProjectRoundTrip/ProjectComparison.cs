// SPDX-License-Identifier: AGPL-3.0-or-later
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
        var before = Tree.Inventory(original, report, countLinks: packed == null);
        var after = Tree.Inventory(restored, report, countLinks: false);
        var trees = new List<string>();
        foreach (var path in before.Keys.Union(after.Keys))
        {
            report.Id(path);
            if (baseline?.GetValueOrDefault(path)?.Encoding == FileEntry.Types.Encoding.Unavailable)
                continue; // The encode failure is already recorded as incomplete.
            if (baseline != null && !baseline.ContainsKey(path) && before.ContainsKey(path))
                report.Issue("inventory", "SourceAdded", path, "格納後に元側へ追加されたため再検査が必要", true);
            else if (baseline != null && baseline.ContainsKey(path) && !before.ContainsKey(path))
                report.Issue("inventory", "SourceRemoved", path, "格納後に元側から消失したため再検査が必要", true);
            else if (!before.TryGetValue(path, out var a))
                report.Issue("inventory", "Extra", path, "復元側にのみ存在");
            else if (!after.TryGetValue(path, out var b))
                report.Issue("inventory", "Missing", path, "復元側で欠落");
            else if (a.LinkTarget != null || b.LinkTarget != null)
            {
                if (a.LinkTarget == null || b.LinkTarget == null)
                    report.Issue("inventory", "FileKind", path, "リンクと実体の違い");
                else if (!LinkOptions.Paths.Equals(a.LinkTarget, b.LinkTarget))
                    report.Issue("inventory", "LinkTarget", path, "リンクの参照先が変更された");
                else report.VerifiedLinks++;
            }
            else if (a.Directory != b.Directory) report.Issue("inventory", "FileKind", path, "ファイルとディレクトリの違い");
            else if (a.Directory) report.Directories++;
            else
            {
                string stage = "open-original";
                try
                {
                    using var first = File.OpenRead(before[path].PhysicalPath);
                    stage = "open-restored";
                    using var second = File.OpenRead(after[path].PhysicalPath);
                    stage = "detect-format";
                    var originalFormat = Tree.Detect(path, first);
                    var restoredFormat = Tree.Detect(path, second);
                    if (originalFormat == ProjectFormat.Yaml || restoredFormat == ProjectFormat.Yaml)
                    {
                        try
                        {
                            var originalFile = Tree.ReadYaml(path, first);
                            var restoredFile = Tree.ReadYaml(path, second);
                            Register(left, path, originalFile);
                            Register(right, path, restoredFile);
                            // An inserted document must not make all later pointers
                            // look redirected, including pointers from other files.
                            if (originalFile.Documents.Count != restoredFile.Documents.Count)
                                foreach (var (i, j) in AlignDocuments(path, originalFile, restoredFile))
                                    if (j >= 0 && restoredFile.Documents[j].FileId is long id)
                                        right.Documents[(path, id)] = i; // -1 for an added document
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
                    else if (originalFormat == restoredFormat && originalFormat is
                        ProjectFormat.JsonAsset or ProjectFormat.BinaryLightingData)
                        report.VerifiedByteAssets[originalFormat.ToString()] =
                            report.VerifiedByteAssets.GetValueOrDefault(originalFormat.ToString()) + 1;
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
                using var first = File.OpenRead(before[path].PhysicalPath);
                var a = Tree.ReadYaml(path, first);
                stage = "compare-restored";
                using var second = File.OpenRead(after[path].PhysicalPath);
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
        var pairs = AlignDocuments(path, first, second);
        foreach (var (i, j) in pairs)
        {
            if (j < 0)
            {
                report.Issue("yaml", "DocumentMissing", path, "復元側で文書が欠落", document: i + 1);
                continue;
            }
            if (i < 0)
            {
                report.Issue("yaml", "DocumentAdded", path, "復元側に文書が追加", document: j + 1);
                continue;
            }
            report.ComparedDocuments++;
            int changes = report.Changes;
            var a = first.Documents[i];
            var b = second.Documents[j];
            if (a.ClassId != b.ClassId || a.Stripped != b.Stripped || a.FileId.HasValue != b.FileId.HasValue)
                report.Issue("yaml", "Header", path, "クラス、文書順、stripped 属性の違い", document: i + 1);
            else if (a.FileId != b.FileId) report.RemappedIds++;
            Visit(path, i + 1, "$", a.Root, b.Root);
            if (changes == report.Changes) report.MatchedDocuments++;
        }
    }

    // Stable anchors disambiguate insertions in the middle. With equal counts
    // keep ordinal identity so reordering cannot silently redirect references.
    IEnumerable<(int, int)> AlignDocuments(string path, UnityYamlFile a, UnityYamlFile b)
    {
        int i = 0, j = 0;
        while (i < a.Documents.Count && j < b.Documents.Count)
        {
            var x = a.Documents[i].FileId;
            var y = b.Documents[j].FileId;
            int delta = (a.Documents.Count - i) - (b.Documents.Count - j);
            if (delta > 0 && x != y && x.HasValue && !right.Documents.ContainsKey((path, x.Value))) yield return (i++, -1);
            else if (delta < 0 && x != y && y.HasValue && !left.Documents.ContainsKey((path, y.Value))) yield return (-1, j++);
            else yield return (i++, j++);
        }
        while (i < a.Documents.Count) yield return (i++, -1);
        while (j < b.Documents.Count) yield return (-1, j++);
    }

    static bool Pointer(YamlMapping map) =>
        map.Entries.All(e => e.Key is YamlScalar { Value: "fileID" or "guid" or "type" } && e.Value is YamlScalar) &&
        map.Values("fileID").Count() == 1 && map.Values("guid").Count() <= 1 && map.Values("type").Count() <= 1;

    // Match repeated scalar keys by occurrence, without losing their order.
    static IEnumerable<(int, int)> AlignFields(YamlMapping a, YamlMapping b)
    {
        if (a.Entries.Count == b.Entries.Count && a.Entries.Zip(b.Entries).All(pair =>
            pair.First.Key is YamlScalar x && pair.Second.Key is YamlScalar y && x.Value == y.Value))
        {
            for (int i = 0; i < a.Entries.Count; i++) yield return (i, i);
            yield break;
        }
        var slots = new Dictionary<(string?, int), Queue<int>>();
        static (string?, int) Key(YamlNode key, int i) => key is YamlScalar s ? (s.Value, -1) : (null, i);
        for (int j = 0; j < b.Entries.Count; j++)
        {
            var k = Key(b.Entries[j].Key, j);
            if (!slots.TryGetValue(k, out var queue)) slots.Add(k, queue = new());
            queue.Enqueue(j);
        }
        for (int i = 0; i < a.Entries.Count; i++)
            yield return (i, slots.TryGetValue(Key(a.Entries[i].Key, i), out var queue) &&
                queue.TryDequeue(out int j) ? j : -1);
        foreach (var j in slots.Values.SelectMany(q => q)) yield return (-1, j);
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

    static int[]? LocalTargets(YamlSequence sequence, bool components, string path, Identities ids)
    {
        var result = new int[sequence.Items.Count];
        for (int i = 0; i < result.Length; i++)
        {
            var item = sequence.Items[i];
            if (components && item is YamlMapping wrapper && wrapper.Entries.Count == 1)
                item = wrapper.Entries[0].Value;
            if (item is not YamlMapping pointer || !Pointer(pointer) ||
                ids.Resolve(Scalar(pointer, "guid"), path) != path ||
                !long.TryParse(Scalar(pointer, "fileID"), out var id) ||
                !ids.Documents.TryGetValue((path, id), out result[i])) return null;
        }
        return result;
    }

    static bool EqualTree(YamlNode a, YamlNode b) => a.Tag == b.Tag && ((a, b) switch
    {
        (YamlScalar x, YamlScalar y) => x.Value == y.Value,
        (YamlSequence x, YamlSequence y) => x.Items.Count == y.Items.Count &&
            x.Items.Zip(y.Items).All(pair => EqualTree(pair.First, pair.Second)),
        (YamlMapping x, YamlMapping y) => x.Entries.Count == y.Entries.Count &&
            x.Entries.Zip(y.Entries).All(pair => EqualTree(pair.First.Key, pair.Second.Key) &&
                EqualTree(pair.First.Value, pair.Second.Value)),
        _ => false
    });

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
            if (s.Items.Count == t.Items.Count && s.Items.Count > 1 &&
                (pos.EndsWith(".m_Component", StringComparison.Ordinal) ||
                 pos.EndsWith(".m_Children", StringComparison.Ordinal) || pos.EndsWith(".m_Roots", StringComparison.Ordinal)))
            {
                bool components = pos.EndsWith(".m_Component", StringComparison.Ordinal);
                var before = LocalTargets(s, components, path, left);
                var after = LocalTargets(t, components, path, right);
                if (before != null && after != null && !before.SequenceEqual(after) &&
                    before.Order().SequenceEqual(after.Order()))
                    Diff(components ? "ComponentOrder" : "HierarchyOrder",
                        components ? "コンポーネント順の変更" : "子またはルートの順序変更");
            }
            int common = Math.Min(s.Items.Count, t.Items.Count);
            int prefix = 0;
            // For a single insertion/deletion, align the unchanged suffix.
            if (s.Items.Count != t.Items.Count)
                while (prefix < common && EqualTree(s.Items[prefix], t.Items[prefix])) prefix++;
            for (int i = 0; i < prefix; i++) Visit(path, doc, $"{pos}[{i}]", s.Items[i], t.Items[i]);
            for (int i = prefix; i < prefix + s.Items.Count - common; i++)
                report.Issue("yaml", "ItemMissing", path, "配列要素が欠落", false, doc, $"{pos}[{i}]", s.Items[i].Line);
            for (int j = prefix; j < prefix + t.Items.Count - common; j++)
                report.Issue("yaml", "ItemAdded", path, "配列要素が追加", false, doc, $"{pos}[{j}]", after: t.Items[j].Line);
            for (int k = prefix; k < common; k++)
            {
                int i = k + s.Items.Count - common;
                Visit(path, doc, $"{pos}[{i}]", s.Items[i], t.Items[k + t.Items.Count - common]);
            }
            return;
        }
        var m = (YamlMapping)a;
        var n = (YamlMapping)b;
        if (m.Entries.Count != n.Entries.Count) Diff("FieldCount", "フィールド数の違い");
        var ga = Scalar(m, "guid");
        var gb = Scalar(n, "guid");
        var fa = Scalar(m, "fileID");
        var fb = Scalar(n, "fileID");
        bool pointer = Pointer(m) && Pointer(n);
        if (pointer)
        {
            report.References++;
            if (!SameTarget(path, ga, gb, fa!, fb!)) Diff("ReferenceTarget", "参照先の変更、未解決化または識別子の不整合");
            else if (ga != gb || fa != fb) report.RemappedIds++;
        }
        int previous = -1;
        foreach (var (i, j) in AlignFields(m, n))
        {
            if (j < 0)
            {
                report.Issue("yaml", "FieldMissing", path, "フィールドが欠落", false, doc, $"{pos}.k{i}", m.Entries[i].Key.Line);
                continue;
            }
            if (i < 0)
            {
                report.Issue("yaml", "FieldAdded", path, "フィールドが追加", false, doc, $"{pos}.k{j}", after: n.Entries[j].Key.Line);
                continue;
            }
            if (j < previous) Diff("FieldOrder", "フィールド順の違い");
            previous = j;
            var (ka, va) = m.Entries[i];
            var (kb, vb) = n.Entries[j];
            Visit(path, doc, $"{pos}.k{i}", ka, kb, isKey: true);
            if (ka is YamlScalar key && kb is YamlScalar other && key.Value == other.Value &&
                va is YamlScalar sa && vb is YamlScalar sb && sa.Tag == sb.Tag)
            {
                if (pointer && key.Value is "guid" or "fileID") continue;
                if (key.Value == "guid" && pos == "$" && path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) &&
                    left.Guids.TryGetValue(sa.Value, out var asset) &&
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
