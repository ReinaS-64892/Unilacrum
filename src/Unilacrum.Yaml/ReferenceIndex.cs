// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Unilacrum.Yaml
{
    public sealed class ReferenceIndex
    {
        private readonly Dictionary<string, List<UnityAsset>> byGuid = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(string, long), List<UnityReference>> incoming = new();
        public IReadOnlyList<UnityAsset> Assets { get; }
        public IReadOnlyList<UnityReference> References { get; }
        public IReadOnlyList<string> Diagnostics { get; }

        public IReadOnlyList<UnityAsset> FindAssets(string guid) =>
            byGuid.TryGetValue(guid, out var matches) ? matches.AsReadOnly() : Array.Empty<UnityAsset>();

        public (ReferenceStatus Status, UnityAsset? Asset, UnityDocument? Document) Resolve(
            UnityAsset source, ResourceReference reference) =>
            UnityReference.Resolve(source, reference.FileId, reference.Guid?.ToLowerInvariant(), byGuid);

        public IReadOnlyList<UnityReference> Incoming(string assetPath, long fileId) =>
            incoming.TryGetValue((assetPath, fileId), out var matches) ? matches.AsReadOnly() : Array.Empty<UnityReference>();

        public ReferenceIndex(IEnumerable<UnityAsset> assets, IEnumerable<string>? diagnostics = null)
        {
            Assets = assets.ToList().AsReadOnly();
            var paths = new HashSet<string>();
            var messages = diagnostics?.ToList() ?? new List<string>();
            foreach (var asset in Assets)
            {
                if (!paths.Add(asset.Path)) throw new InvalidDataException($"Duplicate asset path: {asset.Path}");
                if (asset.Guid == null)
                {
                    messages.Add($"{asset.Path}: no usable .meta GUID.");
                    continue;
                }
                if (!byGuid.TryGetValue(asset.Guid, out var group))
                    byGuid[asset.Guid] = group = new List<UnityAsset>();
                group.Add(asset);
            }
            foreach (var pair in byGuid.Where(p => p.Value.Count > 1))
                messages.Add($"Duplicate GUID {pair.Key}: {string.Join(", ", pair.Value.Select(a => a.Path))}");

            var references = new List<UnityReference>();
            foreach (var asset in Assets)
            {
                Collect(asset, asset.Content, false, references);
                Collect(asset, asset.Metadata, true, references);
            }
            References = references.AsReadOnly();
            Diagnostics = messages.AsReadOnly();
        }

        private void Collect(UnityAsset asset, UnityYamlFile? file, bool metadata, List<UnityReference> results)
        {
            if (file == null) return;
            foreach (var doc in file.Documents)
                foreach (var (path, mapping) in Candidates(doc.Root, "$"))
                {
                    var reference = new UnityReference(asset, metadata, doc, path, mapping, byGuid);
                    results.Add(reference);
                    if (reference.Target == null || reference.FileId == null) continue;
                    var key = (reference.Target.Path, reference.FileId.Value);
                    if (!incoming.TryGetValue(key, out var group)) incoming[key] = group = new List<UnityReference>();
                    group.Add(reference);
                }
        }

        private static IEnumerable<(string, YamlMapping)> Candidates(YamlNode node, string path)
        {
            if (node is YamlSequence seq)
            {
                for (int i = 0; i < seq.Items.Count; i++)
                    foreach (var child in Candidates(seq.Items[i], $"{path}[{i}]")) yield return child;
            }
            else if (node is YamlMapping map)
            {
                if (map.Values("fileID").Any() && map.Entries.All(e =>
                    e.Key is YamlScalar key && key.Value is "fileID" or "guid" or "type"))
                    yield return (path, map);
                foreach (var (key, value) in map.Entries)
                {
                    var label = (key as YamlScalar)?.Value ?? $"[key@{key.Line}]";
                    foreach (var child in Candidates(value, $"{path}.{label}")) yield return child;
                }
            }
        }
    }
}
