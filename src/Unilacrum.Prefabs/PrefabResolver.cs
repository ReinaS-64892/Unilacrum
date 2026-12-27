// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using Unilacrum.Importers;
using Unilacrum.Yaml;
using Unilacrum.Yaml.Wire;
using Kind = Unilacrum.Yaml.Wire.Node.KindOneofCase;

namespace Unilacrum.Prefabs;

public sealed class PrefabResolver
{
    readonly string project;
    readonly Dictionary<string, List<string>> paths = new(StringComparer.OrdinalIgnoreCase);
    readonly PrefabImporters importers;

    public PrefabResolver(string projectPath) : this(projectPath, Array.Empty<IPrefabImporter>()) { }

    public PrefabResolver(string projectPath, params IPrefabImporter[] importers)
    {
        project = Path.GetFullPath(projectPath);
        this.importers = new PrefabImporters(importers);
        var options = new EnumerationOptions { RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        foreach (var folder in new[] { "Assets", "Packages" })
        {
            var dir = Path.Combine(project, folder);
            if (!Directory.Exists(dir) || File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, "*", options))
            {
                if (Path.GetExtension(file).ToLowerInvariant() is not (".prefab" or ".fbx") &&
                    !this.importers.Supports(file)) continue;
                var meta = file + ".meta";
                if (!File.Exists(meta) || File.GetAttributes(meta).HasFlag(FileAttributes.ReparsePoint)) continue;
                var guid = File.ReadLines(meta).FirstOrDefault(l => l.StartsWith("guid: ", StringComparison.Ordinal))?[6..].Trim();
                if (guid == null) continue;
                if (!paths.TryGetValue(guid, out var group)) paths.Add(guid, group = new());
                group.Add(file);
            }
        }
    }

    public UnityYamlFile Flatten(string prefabPath)
    {
        var path = Path.GetFullPath(prefabPath, project);
        if (!path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) || !paths.Values.Any(g => g.Contains(path)))
            throw new ArgumentException("Expected a project prefab with .meta.");
        var file = new YamlFile { Major = 1 };
        file.Documents.Add(Resolve(path, new(), new()));
        var yaml = YamlProtobuf.FromMessage(file);
        SceneYaml.Import(yaml);
        return yaml;
    }

    static ComponentValue Body(Document doc) => ComponentValue.FromDocument(doc).Entries.Single().Value;
    static long Id(ComponentValue reference) => long.Parse(reference["fileID"].Scalar, CultureInfo.InvariantCulture);
    static string Number(long id) => id.ToString(CultureInfo.InvariantCulture);

    static List<Document> Template(SceneDocument scene)
    {
        var yaml = SceneYaml.Export(scene, "Model.prefab").Single().Content!;
        var docs = YamlProtobuf.ToMessage(yaml, false).Documents.ToList();
        foreach (var doc in docs.Where(d => d.ClassId == 4 && !Body(d).Values("m_LocalEulerAnglesHint").Any()))
        {
            doc.Nodes[2].Mapping++;
            doc.Nodes.Add(new Node { Scalar = "m_LocalEulerAnglesHint" });
            doc.Nodes.Add(new Node { Mapping = 3, Flow = true });
            foreach (var axis in new[] { "x", "y", "z" })
            {
                doc.Nodes.Add(new Node { Scalar = axis });
                doc.Nodes.Add(new Node { Scalar = "0" });
            }
        }
        return docs;
    }

    List<Document> Resolve(string path, Dictionary<string, List<Document>> cache, HashSet<string> active, string? guid = null)
    {
        if (cache.TryGetValue(path, out var cached)) return cached;
        if (active.Count >= 128 || !active.Add(path)) throw new InvalidDataException("Circular or too deep prefab dependency.");
        var docs = path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase) ? Template(FbxModel.Read(path).Scene)
            : guid != null && importers.Supports(path) ? Template(importers.Import(path, guid))
            : Expand(path, cache, active);
        active.Remove(path);
        if (docs.Any(d => d.FileId == 0) || docs.Select(d => d.FileId).Distinct().Count() != docs.Count)
            throw new InvalidDataException("Expanded fileID collision.");
        return cache[path] = docs;
    }

    List<Document> Expand(string path, Dictionary<string, List<Document>> cache, HashSet<string> active)
    {
        using var input = File.OpenRead(path);
        var yaml = UnityYamlFile.Read(input);
        var instances = SceneYaml.Import(yaml).Document.PrefabInstances;
        var local = YamlProtobuf.ToMessage(yaml, false).Documents.Where(d => !d.Stripped && d.ClassId != 1001).ToList();
        var result = new List<Document>(local);
        var aliases = new Dictionary<long, long>();
        foreach (var instance in instances)
        {
            if (instance.AddedComponents.Any() || instance.RemovedComponents.Any() || instance.AddedGameObjects.Any()
                || instance.RemovedGameObjects.Any() || instance.ComponentDocuments.Count != 0)
                throw new NotSupportedException("Structural prefab overrides are unsupported.");
            if (!paths.TryGetValue(instance.SourceGuid, out var group) || group.Count != 1)
                throw new InvalidDataException("Missing or ambiguous prefab dependency.");
            var source = Resolve(group.Single(), cache, active, instance.SourceGuid).ToDictionary(d => d.FileId, d => d.Clone());
            var ids = source.Keys.ToDictionary(id => id, id => ImportedObjectIds.Instance(id, instance.FileId));
            var root = source.Values.Single(d => d.ClassId == 4 && Id(Body(d)["m_Father"]) == 0);
            Document Target(ComponentValue reference)
            {
                if (reference["guid"].Scalar != instance.SourceGuid || !source.TryGetValue(Id(reference), out var doc))
                    throw new InvalidDataException("Unresolved override or stripped object.");
                return doc;
            }
            foreach (var stripped in instance.Stripped)
            {
                var original = Target(Body(stripped)["m_CorrespondingSourceObject"]);
                if (original.ClassId != stripped.ClassId) throw new InvalidDataException("Stripped type mismatch.");
                aliases.Add(stripped.FileId, ids[original.FileId]);
            }
            foreach (var mod in instance.Overrides)
            {
                var value = Body(Target(mod["target"]));
                var property = mod["propertyPath"].Scalar;
                Apply(value, property, mod);
            }
            foreach (var doc in source.Values)
            {
                Remap(Body(doc), ids, true);
                doc.FileId = ids[doc.FileId];
                result.Add(doc);
            }
            Body(root)["m_Father"]["fileID"].Scalar = Number(instance.ParentFileId);
        }
        foreach (var doc in local) Remap(Body(doc), aliases, false);
        return result;
    }

    static void Apply(ComponentValue value, string property, ComponentValue mod)
    {
        var parts = property.Split('.');
        for (int i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (value.Kind == Kind.Sequence && part == "Array" && i + 1 < parts.Length)
            {
                var element = parts[++i];
                if (element.StartsWith("data[", StringComparison.Ordinal) && element.EndsWith(']') &&
                    int.TryParse(element.AsSpan(5, element.Length - 6), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                {
                    value = value[index];
                    continue;
                }
                throw new NotSupportedException($"Unsupported array override {property}.");
            }
            if (value.Kind != Kind.Mapping || value.Values("fileID").Any())
                throw new NotSupportedException($"Unsupported override {property}.");
            value = value.Values(part).SingleOrDefault() ?? throw new NotSupportedException($"Unknown override {property}.");
        }
        var reference = mod["objectReference"];
        if (value.Kind == Kind.Scalar && Id(reference) == 0)
        {
            value.Scalar = mod["value"].Scalar;
            return;
        }
        // Imported components often start with a null pointer. Replacing the
        // whole subtree lets an instance bind or clear an external asset.
        if (value.Kind == Kind.Mapping && value.Values("fileID").Any() &&
            value.Entries.All(e => e.Key.Scalar is "fileID" or "guid" or "type"))
        {
            var link = new ResourceReference(reference);
            if (link.IsNull || !link.IsLocal && link.Type.HasValue)
            {
                value.ReplaceWith(link.IsNull ? ComponentValue.Reference(0) : reference);
                return;
            }
        }
        throw new NotSupportedException($"Unsupported reference override {property}.");
    }

    static void Remap(ComponentValue value, Dictionary<long, long> ids, bool requireTarget)
    {
        if (value.Kind == Kind.Sequence)
            foreach (var item in value.Items) Remap(item, ids, requireTarget);
        if (value.Kind != Kind.Mapping) return;
        if (value.Values("fileID").Any() && value.Entries.All(e => e.Key.Scalar is "fileID" or "guid" or "type"))
        {
            if (value.Values("guid").Any(g => g.Scalar != new string('0', 32)) || Id(value) == 0) return;
            if (ids.TryGetValue(Id(value), out var mapped)) value["fileID"].Scalar = Number(mapped);
            else if (requireTarget) throw new InvalidDataException("Unresolved local reference.");
            return;
        }
        foreach (var entry in value.Entries) Remap(entry.Value, ids, requireTarget);
    }
}
