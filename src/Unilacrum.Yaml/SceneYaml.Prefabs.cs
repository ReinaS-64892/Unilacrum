// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Unilacrum.Yaml
{
    public static partial class SceneYaml
    {
        // A root entry can point at the instance itself. A normal parent's
        // m_Children usually points at the stripped root Transform instead.
        private sealed class PrefabLinks
        {
            private readonly Dictionary<long, ScenePrefabInstance> links = new();
            private readonly HashSet<long> strippedTransforms = new();
            private readonly List<ScenePrefabInstance> instances = new();
            public bool IsStrippedTransform(long id) => strippedTransforms.Contains(id);

            public PrefabLinks(SceneDocument scene, UnityYamlFile file, Dictionary<long, UnityDocument> components)
            {
                var stripped = file.Documents.Where(d => d.Stripped).ToLookup(d =>
                {
                    var root = Map(d.Root);
                    if (root.Entries.Count != 1) throw new InvalidDataException("Expected one stripped object.");
                    return Local(Field(Map(root.Entries[0].Value), "m_PrefabInstance"));
                });
                var owners = new Dictionary<long, long>();
                foreach (var group in stripped)
                    foreach (var doc in group)
                        if (doc.ClassId == 1) owners.Add(doc.FileId!.Value, group.Key);

                var added = new Dictionary<long, List<Wire.Document>>();
                if (owners.Count != 0)
                    foreach (var pair in components.ToArray())
                    {
                        var root = Map(pair.Value.Root);
                        if (root.Entries.Count != 1 || root.Entries[0].Value is not YamlMapping body ||
                            Optional(body, "m_GameObject") is not YamlMapping owner ||
                            !owners.TryGetValue(Local(owner), out var instance)) continue;
                        if (!added.TryGetValue(instance, out var list)) added[instance] = list = new();
                        list.Add(YamlProtobuf.ToDocument(pair.Value));
                        components.Remove(pair.Key);
                    }

                foreach (var doc in file.Documents.Where(d => d.ClassId == 1001 && !d.Stripped))
                {
                    long id = doc.FileId!.Value;
                    var prefab = scene.AddPrefabInstance(YamlProtobuf.ToDocument(doc),
                        stripped[id].Select(YamlProtobuf.ToDocument), added.GetValueOrDefault(id));
                    links.Add(id, prefab);
                    instances.Add(prefab);
                    foreach (var alias in stripped[id])
                        if (alias.ClassId is 4 or 224)
                        {
                            links.Add(alias.FileId!.Value, prefab);
                            strippedTransforms.Add(alias.FileId.Value);
                        }
                }
                if (stripped.Any(g => !links.TryGetValue(g.Key, out var owner) || owner.FileId != g.Key))
                    throw new InvalidDataException("Missing PrefabInstance for stripped object.");
            }

            public bool Link(long id, long parent, int index)
            {
                if (!links.TryGetValue(id, out var instance)) return false;
                if (instance.ParentFileId != parent || instance.SiblingIndex.HasValue)
                    throw new InvalidDataException("Inconsistent or repeated PrefabInstance hierarchy link.");
                instance.Data.HierarchyLink = id;
                instance.Data.SiblingIndex = (uint)index;
                return true;
            }

            public void CheckParents(bool explicitRoots)
            {
                foreach (var instance in instances)
                    if (instance.SiblingIndex == null && !IsStrippedTransform(instance.ParentFileId) &&
                        (explicitRoots || instance.ParentFileId != 0))
                        throw new InvalidDataException("Missing PrefabInstance in parent child list.");
            }
        }
    }
}
