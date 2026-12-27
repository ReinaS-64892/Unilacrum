// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Unilacrum.Yaml.Wire;
using static Unilacrum.ComponentValue;

namespace Unilacrum
{
    public sealed class ScenePrefabInstance
    {
        internal readonly Wire.PrefabInstance Data;
        public long FileId => Data.Instance.FileId;
        public long HierarchyLink => Data.HierarchyLink;
        public uint? SiblingIndex => Data.HasSiblingIndex ? Data.SiblingIndex : null;
        public ComponentValue Properties { get; }
        public ComponentValue Source => Required(Properties, "m_SourcePrefab");
        public string SourceGuid => Scalar(Required(Source, "guid"));
        public ComponentValue Modification => Required(Properties, "m_Modification");
        public long ParentFileId => ReferenceId(Required(Modification, "m_TransformParent"));
        public IEnumerable<ComponentValue> Overrides => List("m_Modifications");
        public IEnumerable<ComponentValue> AddedGameObjects => List("m_AddedGameObjects");
        public IEnumerable<ComponentValue> RemovedGameObjects => List("m_RemovedGameObjects");
        public IEnumerable<ComponentValue> AddedComponents => List("m_AddedComponents");
        public IEnumerable<ComponentValue> RemovedComponents => List("m_RemovedComponents");
        public IReadOnlyList<SceneComponent> ComponentDocuments { get; }
        public IEnumerable<Document> Stripped => Data.Stripped.Select(d => d.Clone());
        public Document ToDocument() => Data.Instance.Clone();
        internal IEnumerable<Document> Documents => new[] { Data.Instance }.Concat(Data.Stripped).Concat(Data.AddedComponents);

        internal ScenePrefabInstance(Wire.PrefabInstance data)
        {
            Data = data;
            if (data.Instance == null || data.Instance.ClassId != 1001 || data.Instance.Stripped)
                throw new InvalidDataException("Expected PrefabInstance.");
            Properties = Required(Root(data.Instance), "PrefabInstance");
            ComponentDocuments = data.AddedComponents.Select(d => new SceneComponent(d)).ToList().AsReadOnly();
        }

        internal static ComponentValue Root(Document doc)
        {
            var root = new ComponentValue(doc, 0);
            if (!doc.HasClassId || doc.FileId == 0 || !root.IsWholeDocument || doc.Nodes[0].Mapping != 1)
                throw new InvalidDataException("Invalid prefab document.");
            return root;
        }

        private static ComponentValue? Optional(ComponentValue value, string key)
        {
            if (value.Kind != Node.KindOneofCase.Mapping) throw new InvalidDataException("Expected prefab mapping.");
            var fields = value.Values(key).Take(2).ToArray();
            if (fields.Length > 1) throw new InvalidDataException("Duplicate prefab field.");
            return fields.FirstOrDefault();
        }

        internal static ComponentValue Required(ComponentValue value, string key) =>
            Optional(value, key) ?? throw new InvalidDataException($"Missing prefab field {key}.");

        private static string Scalar(ComponentValue value) => value.Kind == Node.KindOneofCase.Scalar
            ? value.Scalar : throw new InvalidDataException("Expected prefab scalar.");

        internal static long ReferenceId(ComponentValue reference, bool local = true)
        {
            var field = Required(reference, "fileID");
            if (field.Kind != Node.KindOneofCase.Scalar ||
                !long.TryParse(field.Scalar, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ||
                (local && Optional(reference, "guid") is { } guid && Scalar(guid) != "00000000000000000000000000000000"))
                throw new InvalidDataException("Invalid prefab reference.");
            return id;
        }

        private IEnumerable<ComponentValue> List(string field)
        {
            var value = Optional(Modification, field);
            if (value == null) return Array.Empty<ComponentValue>();
            if (value.Kind != Node.KindOneofCase.Sequence) throw new InvalidDataException("Expected override sequence.");
            return value.Items;
        }

        internal void Validate()
        {
            if (ReferenceId(Source, false) == 0 || SourceGuid.Length != 32 ||
                !SourceGuid.All(Uri.IsHexDigit) || SourceGuid.All(c => c == '0'))
                throw new InvalidDataException("Invalid source prefab.");
            foreach (var item in Overrides)
            {
                ReferenceId(Required(item, "target"), false);
                if (Required(item, "propertyPath").Kind != Node.KindOneofCase.Scalar)
                    throw new InvalidDataException("Invalid property override.");
                if (Optional(item, "objectReference") is { } reference) ReferenceId(reference, false);
            }
            foreach (var item in RemovedComponents.Concat(RemovedGameObjects)) ReferenceId(item, false);
            var owners = new HashSet<long>();
            foreach (var doc in Data.Stripped)
            {
                var body = Root(doc).Entries.Single().Value;
                if (!doc.Stripped || ReferenceId(Required(body, "m_PrefabInstance")) != FileId ||
                    ReferenceId(Required(body, "m_CorrespondingSourceObject"), false) == 0)
                    throw new InvalidDataException("Invalid stripped object.");
                if (doc.ClassId == 1) owners.Add(doc.FileId);
            }
            var components = new HashSet<long>();
            foreach (var component in ComponentDocuments)
            {
                if (!owners.Contains(ReferenceId(Required(component.Properties, "m_GameObject"))))
                    throw new InvalidDataException("Invalid prefab component owner.");
                components.Add(component.FileId);
            }
            foreach (var item in AddedComponents)
                if (!components.Remove(ReferenceId(Required(item, "addedObject"))))
                    throw new InvalidDataException("Missing or repeated added component.");
        }
    }

    public sealed partial class SceneNode
    {
        public long PrefabParentFileId => Data.PrefabParentFileId;
    }

    public sealed partial class SceneDocument
    {
        // Leave empty for a fresh asset identity on each export.
        public string AssetGuid { get => Data.AssetGuid; set => Data.AssetGuid = value; }

        private readonly List<ScenePrefabInstance> prefabs = new();
        public IReadOnlyList<ScenePrefabInstance> PrefabInstances { get; }

        public ScenePrefabInstance AddPrefabInstance(Document instance, IEnumerable<Document>? stripped = null,
            IEnumerable<Document>? addedComponents = null, long hierarchyLink = 0, uint? siblingIndex = null)
        {
            var item = new Wire.PrefabInstance { Instance = instance.Clone(), HierarchyLink = hierarchyLink };
            if (siblingIndex.HasValue) item.SiblingIndex = siblingIndex.Value;
            if (stripped != null) item.Stripped.AddRange(stripped.Select(d => d.Clone()));
            if (addedComponents != null) item.AddedComponents.AddRange(addedComponents.Select(d => d.Clone()));
            var prefab = new ScenePrefabInstance(item);
            prefabs.Add(prefab);
            foreach (var doc in prefab.Documents) Track(doc.FileId);
            Data.PrefabInstances.Add(item);
            return prefab;
        }

        public ScenePrefabInstance AddPrefabInstance(long fileId, string sourceGuid, params ComponentValue[] overrides) =>
            AddPrefabInstance(InstanceDocument(fileId, sourceGuid, 0, overrides));

        public ScenePrefabInstance AddNestedPrefab(long fileId, string sourceGuid, long sourceRootTransform,
            long localRootTransform, long parentTransform, uint siblingIndex, params ComponentValue[] overrides)
        {
            if (parentTransform == 0 || sourceRootTransform == 0 || localRootTransform == 0)
                throw new ArgumentException("Expected nonzero transform IDs.");
            var root = Mapping(("m_CorrespondingSourceObject", Reference(sourceRootTransform, sourceGuid)),
                ("m_PrefabInstance", Reference(fileId)), ("m_PrefabAsset", Reference(0)))
                .AsComponent(4, localRootTransform, "Transform");
            root.Stripped = true;
            return AddPrefabInstance(InstanceDocument(fileId, sourceGuid, parentTransform, overrides),
                new[] { root }, hierarchyLink: localRootTransform, siblingIndex: siblingIndex);
        }

        private static Document InstanceDocument(long fileId, string sourceGuid, long parent, ComponentValue[] overrides)
        {
            var modification = Mapping(("serializedVersion", Text("3")), ("m_TransformParent", Reference(parent)),
                ("m_Modifications", Sequence(overrides)), ("m_RemovedComponents", Sequence()),
                ("m_RemovedGameObjects", Sequence()), ("m_AddedGameObjects", Sequence()), ("m_AddedComponents", Sequence()));
            var body = Mapping(("m_ObjectHideFlags", Text("0")), ("serializedVersion", Text("2")),
                ("m_Modification", modification), ("m_SourcePrefab", Reference(100100000, sourceGuid)));
            return body.AsComponent(1001, fileId, "PrefabInstance");
        }

        private void ValidatePrefabs()
        {
            if (AssetGuid.Length != 0)
            {
                if (AssetGuid.Length != 32 || !AssetGuid.All(Uri.IsHexDigit) || AssetGuid.All(c => c == '0'))
                    throw new InvalidDataException("Expected a nonzero asset GUID.");
                if (Manifest.Minor < 4) Manifest.Minor = 4;
            }
            if (prefabs.Count == 0 && !nodes.Any(n => n.PrefabParentFileId != 0)) return;
            if (Manifest.Minor < 4) Manifest.Minor = 4;
            var parents = new Dictionary<long, long>();
            var stripped = new Dictionary<long, long>();
            var transforms = new Dictionary<string, long>();
            var positions = new HashSet<(long, uint)>();
            foreach (var prefab in prefabs)
            {
                prefab.Validate();
                if (prefab.SourceGuid.Equals(AssetGuid, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Prefab cannot instantiate itself.");
                parents.Add(prefab.FileId, prefab.ParentFileId);
                foreach (var doc in prefab.Data.Stripped)
                    if (doc.ClassId is 4 or 224) stripped.Add(doc.FileId, prefab.FileId);
                if (prefab.HierarchyLink != 0 && prefab.HierarchyLink != prefab.FileId &&
                    stripped.GetValueOrDefault(prefab.HierarchyLink) != prefab.FileId)
                    throw new InvalidDataException("Invalid prefab hierarchy link.");
                if (prefab.SiblingIndex is uint index && !positions.Add((prefab.ParentFileId, index)))
                    throw new InvalidDataException("Repeated prefab sibling index.");
            }
            foreach (var node in nodes)
                if (node.UnityIds() is { } pair) transforms.Add(node.Id, pair.Transform);
            foreach (var node in nodes)
            {
                if (node.PrefabParentFileId != 0 && (node.ParentId != null || !stripped.ContainsKey(node.PrefabParentFileId)))
                    throw new InvalidDataException("Invalid stripped transform parent.");
                if (transforms.TryGetValue(node.Id, out var tr))
                    parents.Add(tr, node.ParentId == null ? node.PrefabParentFileId : transforms.GetValueOrDefault(node.ParentId));
            }
            var localTransforms = transforms.Values.ToHashSet();
            var added = new HashSet<long>();
            foreach (var prefab in prefabs)
            {
                if (prefab.ParentFileId != 0 && !stripped.ContainsKey(prefab.ParentFileId) &&
                    !localTransforms.Contains(prefab.ParentFileId))
                    throw new InvalidDataException("Prefab parent is not a Transform.");
                foreach (var entry in prefab.AddedGameObjects)
                {
                    var id = ScenePrefabInstance.ReferenceId(ScenePrefabInstance.Required(entry, "addedObject"));
                    if (!added.Add(id) || !parents.TryGetValue(stripped.GetValueOrDefault(id, id), out var parent) ||
                        stripped.GetValueOrDefault(parent) != prefab.FileId)
                        throw new InvalidDataException("Invalid added GameObject link.");
                }
            }
            // Collapse stripped transform aliases for cycle detection only.
            var done = new HashSet<long>();
            foreach (var id in parents.Keys)
            {
                var path = new HashSet<long>();
                long current = id;
                while (current != 0 && !done.Contains(current))
                {
                    if (!path.Add(current) || !parents.TryGetValue(current, out var parent))
                        throw new InvalidDataException("Missing parent or cyclic prefab hierarchy.");
                    current = stripped.GetValueOrDefault(parent, parent);
                }
                done.UnionWith(path);
            }
        }
    }
}
