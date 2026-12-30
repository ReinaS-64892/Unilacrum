// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using Unilacrum.Yaml;

namespace Unilacrum.Prefabs;

/// <summary>Resolves source IDs for one model, preferring saved importer identities.</summary>
public sealed class FbxObjectIds
{
    readonly Dictionary<(int Class, string Name), long> named = new();
    readonly bool hasImporter;

    public static FbxObjectIds Read(string modelPath) => Read(modelPath, new YamlAssetCache());

    private sealed record Identity(int Class, string Name, long Id);
    private sealed record Table(bool HasImporter, Identity[] Rows);

    private FbxObjectIds(Table table)
    {
        hasImporter = table.HasImporter;
        foreach (var row in table.Rows) named.Add((row.Class, row.Name), row.Id);
    }

    internal static FbxObjectIds Read(string modelPath, YamlAssetCache cache)
    {
        using var meta = File.OpenRead(modelPath + ".meta");
        var entry = cache.Entry("model-ids", cache.Digest(meta));
        if (entry?.Read() is { } bytes)
        {
            try
            {
                if (System.Text.Json.JsonSerializer.Deserialize<Table>(bytes) is { Rows: not null } table)
                    return new FbxObjectIds(table);
            }
            catch (System.Text.Json.JsonException) { }
        }
        var result = new FbxObjectIds(UnityYamlFile.Read(meta));
        entry?.Write(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new Table(result.hasImporter,
            result.named.Select(p => new Identity(p.Key.Class, p.Key.Name, p.Value)).ToArray())));
        return result;
    }

    public FbxObjectIds(UnityYamlFile metadata)
    {
        if (metadata.Documents.SingleOrDefault()?.Root is not YamlMapping root)
            throw new InvalidDataException("Expected model metadata.");
        // A minimal sidecar with only a GUID has no saved identities.
        if (!root.Values("ModelImporter").Any()) return;
        if (root.Values("ModelImporter").SingleOrDefault() is not YamlMapping importer)
            throw new InvalidDataException("Expected ModelImporter metadata.");
        hasImporter = true;

        // The explicit table wins over legacy recycle names and clip records.
        if (importer.Values("internalIDToNameTable").SingleOrDefault() is YamlSequence table)
            foreach (var item in table.Items)
            {
                if (item is not YamlMapping row ||
                    row.Values("first").SingleOrDefault() is not YamlMapping { Entries.Count: 1 } first ||
                    first.Entries[0].Key is not YamlScalar type ||
                    !int.TryParse(type.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int classId) ||
                    FbxModel.GetSetting(row, "second") is not string name ||
                    !named.TryAdd((classId, name), FileId(first.Entries[0].Value)))
                    throw new InvalidDataException("Invalid or ambiguous model identity.");
            }
        if (importer.Values("fileIDToRecycleName").SingleOrDefault() is YamlMapping legacy)
            foreach (var (key, value) in legacy.Entries)
            {
                long id = FileId(key);
                // Editor import diagnostics have a fixed ID outside the class-based legacy range.
                if (id == 2186277476908879412L && value is YamlScalar { Value: "ImportLogs" }) continue;
                if (value is not YamlScalar name || id / 100000 is < 1 or > int.MaxValue)
                    throw new InvalidDataException("Invalid recycled model identity.");
                named.TryAdd(((int)(id / 100000), name.Value), id);
            }
        if (importer.Values("animations").SingleOrDefault() is YamlMapping animations &&
            animations.Values("clipAnimations").SingleOrDefault() is YamlSequence clips)
            foreach (var clip in clips.Items.OfType<YamlMapping>())
                if (FbxModel.GetSetting(clip, "name") is string name &&
                    long.TryParse(FbxModel.GetSetting(clip, "internalID"), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out long id) && id != 0)
                    named.TryAdd((74, name), id);
    }

    static long FileId(YamlNode value) =>
        value is YamlScalar scalar && long.TryParse(scalar.Value, NumberStyles.Integer,
            CultureInfo.InvariantCulture, out long id) && id != 0 ? id :
            throw new InvalidDataException("Invalid model fileID.");

    static string NodeName(string path) => path.Length == 0 ? "//RootNode" : path[(path.LastIndexOf('/') + 1)..];

    public long GameObject(string path) => named.TryGetValue((1, NodeName(path)), out var id)
        ? id : ModelIds.GameObject(path);
    public long Component(string path, int classId, string type) =>
        named.TryGetValue((classId, NodeName(path)), out var id) ? id : ModelIds.Component(path, type);
    public long Mesh(string name) => named.TryGetValue((43, name), out var id) ? id : ModelIds.Mesh(name);

    public bool HasMaterialIds => named.Keys.Any(k => k.Class == 21);
    public bool TryGetMaterial(string name, out long id) => named.TryGetValue((21, name), out id);
    public const long SingleMaterialId = 2100000;

    public SceneAnimation? FindClip(IReadOnlyList<SceneAnimation> clips, long fileId)
    {
        var names = named.Where(p => p.Key.Class == 74 && p.Value == fileId).Select(p => p.Key.Name).ToArray();
        if (names.Length > 1) throw new InvalidDataException($"Ambiguous FBX animation fileID {fileId}.");
        // A real ModelImporter assigns generated IDs even when the table is
        // empty and there is just one clip. Keep the old single-clip convention
        // only for a minimal GUID-only sidecar.
        if (names.Length == 0 && (hasImporter || fileId != 7400000))
        {
            // A saved table may describe earlier takes. A newly named take
            // still has a generated ID, including its occurrence among duplicates.
            var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var clip in clips)
            {
                int index = occurrences.GetValueOrDefault(clip.Name);
                occurrences[clip.Name] = index + 1;
                if (index == 0 && named.ContainsKey((74, clip.Name))) continue;
                if (ModelIds.AnimationClip(clip.Name, index) == fileId) return clip;
            }
            return null;
        }
        var candidates = clips.Where(c => names.Length == 0 || c.Name == names[0]).ToArray();
        if (candidates.Length != 1)
            throw new InvalidDataException($"Expected one FBX animation for {fileId}, found {candidates.Length}.");
        return candidates[0];
    }
}
