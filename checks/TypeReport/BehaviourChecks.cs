// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Unilacrum;
using Unilacrum.Analysis;
using Unilacrum.Behaviours;
using Unilacrum.Yaml;
using YamlKind = Unilacrum.Yaml.Wire.Node.KindOneofCase;

internal sealed class BehaviourCounts
{
    public int Instances { get; set; }
    public int Resolved { get; set; }
    public Dictionary<BehaviourFieldStatus, int> Fields { get; } = [];
    public Dictionary<BehaviourFieldStatus, int> NestedFields { get; } = [];
}

// Only counters, fixed error categories and validated aliases cross the privacy boundary.
internal sealed class BehaviourChecks
{
    public int Files { get; private set; }
    public int VerifiedFiles { get; private set; }
    public int VerifiedDocuments { get; private set; }
    public BehaviourCounts Totals { get; } = new();
    public SortedDictionary<string, BehaviourCounts> ByScript { get; } = [];
    public Dictionary<string, int> Failures { get; } = [];
    private readonly List<object> localFiles = [];
    private readonly List<object> examples = [];

    // Local only. Group by declaration context, never by a value or collection index.
    private sealed record Unknown(string Script, string Component, string Owner, string Field,
        string? Type, BehaviourFieldStatus Status, YamlKind YamlKind, bool Nested);
    private readonly Dictionary<Unknown, int> unknowns = [];

    // Use only an explicit assembly::full.type paired with an external script.
    // Empty identifiers are common. Never derive fileIDs from type names.
    public static IEnumerable<ScriptBinding> Identifiers(ReferenceIndex assets)
    {
        static YamlNode? One(YamlMapping node, string key)
        {
            var matches = node.Values(key).Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }

        foreach (var asset in assets.Assets)
        {
            if (asset.Content == null || Path.GetExtension(asset.Path).ToLowerInvariant() is not (".prefab" or ".unity"))
                continue;
            foreach (var doc in asset.Content.Documents)
            {
                if (doc.Stripped || doc.ClassId != 114 || doc.Root is not YamlMapping root ||
                    One(root, "MonoBehaviour") is not YamlMapping body ||
                    One(body, "m_EditorClassIdentifier") is not YamlScalar identifier ||
                    string.IsNullOrEmpty(identifier.Value) ||
                    One(body, "m_Script") is not YamlMapping script ||
                    One(script, "guid") is not YamlScalar guid || guid.Value.Length != 32 || !guid.Value.All(Uri.IsHexDigit) ||
                    One(script, "fileID") is not YamlScalar id ||
                    !long.TryParse(id.Value, System.Globalization.NumberStyles.AllowLeadingSign,
                        System.Globalization.CultureInfo.InvariantCulture, out long fileId) || fileId == 0) continue;
                var parts = identifier.Value.Split("::");
                if (parts.Length == 2 && parts.All(p => p.Length > 0))
                    yield return new(guid.Value, fileId, parts[0], parts[1]);
            }
        }
    }

    public static BehaviourChecks Run(ReferenceIndex assets, string local, ScriptIndex index,
        Dictionary<string, Script> scripts, JsonSerializerOptions json)
    {
        var result = new BehaviourChecks();
        var aliases = scripts.ToLookup(p => (p.Value.Guid.ToLowerInvariant(), p.Value.FileId), p => p.Key);
        var directory = Directory.CreateDirectory(Path.Combine(local, "scenes")).FullName;
        foreach (var asset in assets.Assets)
        {
            var ext = Path.GetExtension(asset.Path).ToLowerInvariant();
            if (ext is not (".prefab" or ".unity")) continue;
            string id = $"F{++result.Files:D6}";
            string stage = "Import";
            try
            {
                if (asset.Content == null) throw new InvalidDataException();
                var scene = SceneYaml.Import(asset.Content, assets).Document;
                scene.AssetGuid = asset.Guid ?? "";
                stage = "Bind";
                index.Bind(scene);
                stage = "Package";
                using var stream = new MemoryStream();
                ScenePackage.Write(stream, scene);
                stream.Position = 0;
                var restored = ScenePackage.Read(stream);
                if (!scene.BehaviourSchemas.SequenceEqual(restored.BehaviourSchemas))
                    throw new InvalidDataException();
                stage = "Fields";
                foreach (var instance in restored.MonoBehaviours)
                {
                    var ids = instance.Script?.Guid is string guid
                        ? aliases[(guid.ToLowerInvariant(), instance.Script.FileId)].Take(2).ToArray() : [];
                    result.Record(instance, id, ids.Length == 1 ? ids[0] : "Unmapped");
                }
                stage = "Export";
                var exported = SceneYaml.Export(restored, "Test" + ext)[0];
                stage = "Compare";
                static bool IsScript(UnityDocument doc) => doc.ClassId == 114 && !doc.Stripped;
                var original = asset.Content.Documents.Where(IsScript).ToArray();
                if (original.Length != exported.Content!.Documents.Count(IsScript) ||
                    original.Any(doc => doc.FileId is not long fileId || exported.Find(fileId) is not { } copy ||
                        !YamlProtobuf.SameStructure(YamlProtobuf.ToDocument(doc), YamlProtobuf.ToDocument(copy))))
                    throw new InvalidDataException();
                stage = "Save";
                using (var output = File.Open(Path.Combine(directory, id + ".ulac"), FileMode.CreateNew))
                    stream.WriteTo(output);
                result.VerifiedFiles++;
                result.VerifiedDocuments += original.Length;
                result.localFiles.Add(new { Id = id, asset.Path, Stage = "Verified" });
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                result.Failures[stage] = result.Failures.GetValueOrDefault(stage) + 1;
                result.localFiles.Add(new { Id = id, asset.Path, Stage = stage, Error = error.GetType().Name });
            }
        }
        File.WriteAllText(Path.Combine(local, "scene-checks.json"),
            JsonSerializer.Serialize(new { Files = result.localFiles, Examples = result.examples }, json));
        var unknowns = result.unknowns.OrderByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key.Script, StringComparer.Ordinal)
            .ThenBy(pair => pair.Key.Field, StringComparer.Ordinal)
            .Select(pair => new { pair.Key.Script, pair.Key.Component, pair.Key.Owner, pair.Key.Field,
                pair.Key.Type, pair.Key.Status, pair.Key.YamlKind, pair.Key.Nested, Count = pair.Value });
        File.WriteAllText(Path.Combine(local, "unknown-fields.json"), JsonSerializer.Serialize(unknowns, json));
        return result;
    }

    private void Record(SceneBehaviour instance, string file, string alias)
    {
        if (!ByScript.TryGetValue(alias, out var counts)) ByScript.Add(alias, counts = new());
        Totals.Instances++;
        counts.Instances++;
        if (!instance.Resolved) return;
        Totals.Resolved++;
        counts.Resolved++;
        foreach (var field in instance.Fields) Visit(field, null, instance.TypeName!);

        void Visit(BehaviourField field, string? parent, string owner)
        {
            var status = field.Status;
            var all = parent == null ? Totals.Fields : Totals.NestedFields;
            var perScript = parent == null ? counts.Fields : counts.NestedFields;
            all[status] = all.GetValueOrDefault(status) + 1;
            perScript[status] = perScript.GetValueOrDefault(status) + 1;
            if (status is BehaviourFieldStatus.UnknownField or BehaviourFieldStatus.UnknownType)
            {
                var key = new Unknown(alias, instance.TypeName!, owner, field.SerializedName!,
                    field.Value?.Type, status, field.Raw!.Kind, parent != null);
                unknowns[key] = unknowns.GetValueOrDefault(key) + 1;
            }
            var name = parent == null ? field.Name : parent + "." + field.Name;
            if (status != BehaviourFieldStatus.Matched && examples.Count < 1000)
                examples.Add(new { File = file, Script = alias, instance.Component.FileId, Field = name, field.SerializedName, Status = status });
            if (field.Value is not { ValueKind: BehaviourKind.Struct or BehaviourKind.Class } value) return;
            if (value.Shape == BehaviourShape.Value) VisitObject(value, name);
            else if (value.Raw.Kind == YamlKind.Sequence && value.Shape is BehaviourShape.Array or BehaviourShape.List)
            {
                int i = 0;
                foreach (var item in value.Items) VisitObject(item, $"{name}[{i++}]");
            }
        }

        void VisitObject(BehaviourValue value, string name)
        {
            if (value.Raw.Kind == YamlKind.Mapping)
                foreach (var child in value.Fields) Visit(child, name, value.Type);
        }
    }
}
