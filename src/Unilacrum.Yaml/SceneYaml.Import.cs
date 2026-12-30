// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;

namespace Unilacrum.Yaml
{
    public enum OmissionKind { Settings, Component, Unattached, Active, Layer, Tag, StaticFlags, Rendering, RectTransformLayout }

    public sealed class SceneOmission
    {
        public OmissionKind Kind { get; }
        public UnityDocument Document { get; }
        public string Description { get; }

        internal SceneOmission(OmissionKind kind, UnityDocument document, string description)
        {
            Kind = kind;
            Document = document;
            Description = description;
        }
    }

    public enum LinkReason { PartialPair, MultipleOrNoMaterials, Disabled, MeshReference, MaterialReference, MaterialFormat, MeshFormat }

    public sealed class SceneImport
    {
        public SceneDocument Document { get; }
        public IReadOnlyList<string> Diagnostics { get; }

        public IReadOnlyList<SceneOmission> Omissions { get; }

        public IReadOnlyDictionary<string, LinkReason> LinkedRenderers { get; }

        internal SceneImport(SceneDocument document, List<SceneOmission> omissions, Dictionary<string, LinkReason> links)
        {
            Document = document;
            LinkedRenderers = links;
            Omissions = omissions.AsReadOnly();
            Diagnostics = omissions.ConvertAll(item => item.Description).AsReadOnly();
        }
    }

    public static partial class SceneYaml
    {
        private static YamlMapping Map(YamlNode node) => node as YamlMapping ??
            throw new InvalidDataException($"Expected a mapping at line {node.Line}.");

        private static YamlNode? Optional(YamlMapping map, string key)
        {
            var values = map.Values(key).Take(2).ToList();
            if (values.Count > 1) throw new InvalidDataException($"Duplicate {key} at line {map.Line}.");
            return values.FirstOrDefault();
        }

        private static YamlNode Field(YamlMapping map, string key) => Optional(map, key) ??
            throw new InvalidDataException($"Missing {key} at line {map.Line}.");

        private static string Text(YamlMapping map, string key) => (Field(map, key) as YamlScalar)?.Value ??
            throw new InvalidDataException($"Expected a scalar {key} at line {map.Line}.");

        private static IReadOnlyList<YamlNode> Items(YamlMapping map, string key) =>
            (Field(map, key) as YamlSequence)?.Items ??
            throw new InvalidDataException($"Expected a sequence {key} at line {map.Line}.");

        private static int Int(YamlMapping map, string key) =>
            int.TryParse(Text(map, key), NumberStyles.Integer, Invariant, out int result)
                ? result : throw new InvalidDataException($"Invalid {key} at line {map.Line}.");

        private static uint StaticFlags(YamlMapping go)
        {
            const string key = "m_StaticEditorFlags";
            if (Optional(go, key) == null) return 0;
            // Both signed and unsigned decimal spellings occur in serialized masks.
            if (!long.TryParse(Text(go, key), NumberStyles.Integer, Invariant, out long mask) ||
                mask < int.MinValue || mask > uint.MaxValue)
                throw new InvalidDataException($"Invalid static flags at line {go.Line}.");
            return unchecked((uint)mask);
        }

        private static float Number(YamlMapping map, string key) =>
            float.TryParse(Text(map, key), NumberStyles.Float, Invariant, out float result) && float.IsFinite(result)
                ? result : throw new InvalidDataException($"Invalid {key} at line {map.Line}.");

        private static Vector3 Vector(YamlMapping map) => new(Number(map, "x"), Number(map, "y"), Number(map, "z"));

        private static long Local(YamlNode node)
        {
            var map = Map(node);
            if ((Optional(map, "guid") != null && Text(map, "guid") != UnityAsset.ZeroGuid) ||
                !long.TryParse(Text(map, "fileID"), NumberStyles.Integer, Invariant, out long id))
                throw new InvalidDataException($"Invalid local reference at line {map.Line}.");
            return id;
        }

        private static YamlMapping Body(UnityDocument doc, string type) => Map(Field(Map(doc.Root), type));

        private static (string Id, YamlMapping Body) Resolve(YamlNode node, ReferenceIndex? resources,
            int classId, string type)
        {
            var map = Map(node);
            if (Optional(map, "guid") == null || resources == null)
                throw new NotSupportedException($"Expected an indexed external {type} at line {map.Line}.");
            var guid = Text(map, "guid").ToLowerInvariant();
            var matches = resources.FindAssets(guid);
            if (matches.Count != 1 || !long.TryParse(Text(map, "fileID"), NumberStyles.Integer, Invariant, out var id)
                || matches[0].Find(id) is not UnityDocument doc || doc.ClassId != classId)
                throw new NotSupportedException($"Unresolved {type} {guid} at line {map.Line}.");
            return (guid + ":" + id.ToString(Invariant), Body(doc, type));
        }

        // Recognize only our default, shared-mesh shape. Preserve customized colliders verbatim.
        private static bool IsDefaultCollider(UnityDocument doc, string meshId)
        {
            if (Map(doc.Root).Values("MeshCollider").SingleOrDefault() is not YamlMapping body ||
                body.Entries.Count != 8 || Optional(body, "m_Mesh") is not YamlMapping mesh ||
                mesh.Entries.Count != 3 || Optional(body, "m_GameObject") is not YamlMapping owner ||
                owner.Entries.Count != 1) return false;
            bool Is(string key, string value) => Optional(body, key) is YamlScalar scalar && scalar.Value == value;
            return Is("m_ObjectHideFlags", "0") && Is("serializedVersion", "5") && Is("m_IsTrigger", "0") &&
                Is("m_Enabled", "1") && Is("m_Convex", "0") && Is("m_CookingOptions", "30") &&
                Optional(mesh, "type") is YamlScalar { Value: "2" } &&
                Optional(mesh, "guid") is YamlScalar guid && Optional(mesh, "fileID") is YamlScalar id &&
                guid.Value.ToLowerInvariant() + ":" + id.Value == meshId;
        }

        private static Vector3 ReadColor(YamlMapping mat)
        {
            var shader = Map(Field(mat, "m_Shader"));
            if (Text(shader, "fileID") != "10755" || Text(shader, "guid") != "0000000000000000f000000000000000")
                throw new NotSupportedException("Expected the built-in Unlit/Color shader.");
            var colors = Items(Map(Field(mat, "m_SavedProperties")), "m_Colors");
            foreach (var item in colors)
            {
                if (Optional(Map(item), "_Color") is not YamlMapping color) continue;
                if (Number(color, "a") != 1) throw new NotSupportedException("Expected opaque color.");
                return new Vector3(Number(color, "r"), Number(color, "g"), Number(color, "b"));
            }
            throw new InvalidDataException("Missing _Color.");
        }

        private static LinkReason? ImportRendering(SceneNode node, SceneDocument scene, YamlMapping? filter,
            YamlMapping? renderer, ReferenceIndex? resources)
        {
            if (filter == null && renderer == null) return null;
            if (filter == null || renderer == null) return LinkReason.PartialPair;
            var slots = Items(renderer, "m_Materials");
            if (slots.Count == 0 || slots.Any(slot => slot is YamlMapping reference &&
                Optional(reference, "fileID") is YamlScalar fileId &&
                long.TryParse(fileId.Value, NumberStyles.Integer, Invariant, out long id) && id == 0))
                return LinkReason.MultipleOrNoMaterials;
            if (Optional(renderer, "m_Enabled") != null && Int(renderer, "m_Enabled") != 1)
                return LinkReason.Disabled;

            // Only unsupported projections become links. Corrupt asset data still fails validation.
            var reason = LinkReason.MeshReference;
            try
            {
                var mesh = Resolve(Field(filter, "m_Mesh"), resources, 43, "Mesh");
                reason = LinkReason.MeshFormat;
                scene.Meshes.TryGetValue(mesh.Id, out var registeredMesh);
                int subMeshCount = registeredMesh?.SubMeshIndexCounts.Count ?? Items(mesh.Body, "m_SubMeshes").Count;
                if (subMeshCount == 0) return LinkReason.MeshFormat;
                if (slots.Count != subMeshCount) return LinkReason.MultipleOrNoMaterials;

                var materialIds = new string[slots.Count];
                var pendingMaterials = new Dictionary<string, Vector3>();
                for (int i = 0; i < slots.Count; i++)
                {
                    reason = LinkReason.MaterialReference;
                    var mat = Resolve(slots[i], resources, 21, "Material");
                    materialIds[i] = mat.Id;
                    reason = LinkReason.MaterialFormat;
                    if (!scene.Materials.ContainsKey(mat.Id) && !pendingMaterials.ContainsKey(mat.Id))
                        pendingMaterials.Add(mat.Id, ReadColor(mat.Body));
                }
                if (registeredMesh == null)
                {
                    reason = LinkReason.MeshFormat;
                    var (vertices, indices, normals, tangents, colors, uv0, subMeshes, additionalUvs) = ReadMesh(mesh.Body);
                    scene.AddMesh(mesh.Id, vertices, indices, normals, tangents, colors, uv0,
                        subMeshes.Length == 1 ? null : subMeshes, additionalUvs, null,
                        Optional(mesh.Body, "m_IsReadable") == null || Int(mesh.Body, "m_IsReadable") != 0,
                        Int(mesh.Body, "m_IndexFormat") == 1 && vertices.Length <= ushort.MaxValue,
                        (Optional(mesh.Body, "m_Name") as YamlScalar)?.Value);
                }
                foreach (var mat in pendingMaterials) scene.AddHdrMaterial(mat.Key, mat.Value);
                node.MeshId = mesh.Id;
                node.SetMaterials(materialIds);
                return null;
            }
            catch (NotSupportedException)
            {
                return reason;
            }
        }

        public static SceneImport Import(UnityYamlFile file, ReferenceIndex? resources = null, bool allowLoss = false)
        {
            var scene = new SceneDocument();
            var omissions = new List<SceneOmission>();
            var links = new Dictionary<string, LinkReason>();
            void Loss(OmissionKind kind, UnityDocument document, string message)
            {
                if (!allowLoss) throw new NotSupportedException(message);
                omissions.Add(new SceneOmission(kind, document, message));
            }

            var objects = new Dictionary<long, UnityDocument>();
            var transforms = new Dictionary<long, YamlMapping>();
            var owners = new Dictionary<long, long>();
            var components = new Dictionary<long, UnityDocument>();
            var parents = new Dictionary<long, long>();
            var childLists = new Dictionary<long, long[]>();
            long[]? roots = null;
            foreach (var doc in file.Documents)
            {
                if (doc.FileId is not long id) throw new InvalidDataException("Expected Unity document headers.");
                if (doc.Stripped || doc.ClassId == 1001) continue;
                switch (doc.ClassId)
                {
                    case 1:
                        objects.Add(id, doc);
                        break;
                    case 4:
                    case 224:
                        if (doc.ClassId == 224)
                            Loss(OmissionKind.RectTransformLayout, doc, $"RectTransform {id} layout cannot be represented by Transform.");
                        var tr = Body(doc, doc.ClassId == 224 ? "RectTransform" : "Transform");
                        transforms.Add(id, tr);
                        owners.Add(id, Local(Field(tr, "m_GameObject")));
                        parents.Add(id, Local(Field(tr, "m_Father")));
                        childLists.Add(id, Items(tr, "m_Children").Select(Local).ToArray());
                        break;
                    case RootsClass:
                        if (roots != null) throw new InvalidDataException("Duplicate SceneRoots.");
                        roots = Items(Body(doc, "SceneRoots"), "m_Roots").Select(Local).ToArray();
                        break;
                    case 29: case 104: case 157: case 196:
                        scene.AddSetting(YamlProtobuf.ToDocument(doc));
                        break;
                    default:
                        components.Add(id, doc);
                        break;
                }
            }
            var prefabs = new PrefabLinks(scene, file, components);
            if (objects.Count == 0 && roots == null && scene.PrefabInstances.Count == 0 && scene.Settings.Count == 0)
                throw new InvalidDataException("No GameObjects or SceneRoots.");
            if (objects.Count != transforms.Count || owners.Values.Distinct().Count() != objects.Count ||
                owners.Values.Any(o => !objects.ContainsKey(o)))
                throw new InvalidDataException("GameObjects and Transforms must be paired one to one.");

            var queue = new Queue<long>();
            var seen = new HashSet<long>();
            void Enqueue(long id, long parent)
            {
                if (!parents.TryGetValue(id, out long actual) || actual != parent || !seen.Add(id))
                    throw new InvalidDataException($"Invalid, repeated or inconsistent Transform link {parent} -> {id}.");
                queue.Enqueue(id);
            }
            var legacyRoots = transforms.Where(p => parents[p.Key] == 0)
                .OrderBy(p => Optional(p.Value, "m_RootOrder") == null ? 0 : Int(p.Value, "m_RootOrder"))
                .Select(p => p.Key);
            var rootIds = roots ?? legacyRoots.ToArray();
            for (int i = 0; i < rootIds.Length; i++)
                if (!prefabs.Link(rootIds[i], 0, i)) Enqueue(rootIds[i], 0);
            foreach (var pair in parents)
                if (prefabs.IsStrippedTransform(pair.Value)) Enqueue(pair.Key, pair.Value);

            string NodeId(long tr) => FormattableString.Invariant($"unity:{owners[tr]}:{tr}");
            while (queue.Count > 0)
            {
                long trId = queue.Dequeue();
                long goId = owners[trId];
                var tr = transforms[trId];
                var go = Body(objects[goId], "GameObject");
                long parent = parents[trId];
                bool added = prefabs.IsStrippedTransform(parent);
                var node = scene.AddNode(NodeId(trId), Text(go, "m_Name"),
                    parent == 0 || added ? null : NodeId(parent));
                if (added) node.Data.PrefabParentFileId = parent;
                node.LocalPosition = Vector(Map(Field(tr, "m_LocalPosition")));
                node.LocalScale = Vector(Map(Field(tr, "m_LocalScale")));
                var q = Map(Field(tr, "m_LocalRotation"));
                node.LocalRotation = new Quaternion(Vector(q), Number(q, "w"));
                var children = childLists[trId];
                for (int i = 0; i < children.Length; i++)
                    if (!prefabs.Link(children[i], trId, i)) Enqueue(children[i], trId);
                if (Optional(go, "m_IsActive") != null)
                    node.Active = Int(go, "m_IsActive") switch
                    {
                        0 => false,
                        1 => true,
                        _ => throw new InvalidDataException($"Invalid active state at line {go.Line}.")
                    };
                if (Optional(go, "m_Layer") != null) node.Layer = Int(go, "m_Layer");
                if (Optional(go, "m_TagString") != null) node.Tag = Text(go, "m_TagString");
                node.StaticFlags = StaticFlags(go);

                bool hasTransform = false;
                var attached = new List<UnityDocument>();
                var order = new List<long>();
                YamlMapping? filter = null, renderer = null;
                foreach (var item in Items(go, "m_Component"))
                {
                    var entry = Map(item);
                    // Earlier Unity versions used class numbers as component keys.
                    if (entry.Entries.Count != 1 || entry.Entries[0].Key is not YamlScalar key ||
                        (key.Value != "component" && !int.TryParse(key.Value, out _)))
                        throw new InvalidDataException($"Invalid component entry at line {entry.Line}.");
                    long componentId = Local(entry.Entries[0].Value);
                    order.Add(componentId);
                    if (componentId == trId && !hasTransform) { hasTransform = true; continue; }
                    if (!components.Remove(componentId, out var doc))
                        throw new InvalidDataException($"{goId}: invalid component {componentId}.");
                    attached.Add(doc);
                    var root = Map(doc.Root);
                    if (root.Entries.Count != 1) throw new InvalidDataException("Expected one component type.");
                    var body = Map(root.Entries[0].Value);
                    if (Local(Field(body, "m_GameObject")) != goId)
                        throw new InvalidDataException($"Component {componentId} has a different owner.");
                    if (doc.ClassId is not (33 or 23)) continue;
                    body = Body(doc, doc.ClassId == 33 ? "MeshFilter" : "MeshRenderer");
                    if (doc.ClassId == 33 && filter == null) filter = body;
                    else if (doc.ClassId == 23 && renderer == null) renderer = body;
                    else throw new InvalidDataException($"Duplicate component class {doc.ClassId}.");
                }
                if (!hasTransform) throw new InvalidDataException($"Missing Transform link on {goId}.");
                if (ImportRendering(node, scene, filter, renderer, resources) is LinkReason reason)
                    links.Add(node.Id, reason);

                // Keep all extra documents, including the original render pair when
                // it could not be projected onto the typed resource model.
                foreach (var doc in attached)
                {
                    if (node.MeshId.Length > 0 && doc.ClassId == 33) node.Data.MeshFilterFileId = doc.FileId!.Value;
                    else if (node.MeshId.Length > 0 && doc.ClassId == 23) node.Data.MeshRendererFileId = doc.FileId!.Value;
                    else if (node.MeshId.Length > 0 && doc.ClassId == 64 && !node.MeshCollider &&
                        IsDefaultCollider(doc, node.MeshId))
                    {
                        node.MeshCollider = true;
                        node.Data.MeshColliderFileId = doc.FileId!.Value;
                    }
                    else node.Attach(YamlProtobuf.ToDocument(doc));
                }
                if (attached.Count > 0) node.Data.ComponentOrder.AddRange(order);
            }
            prefabs.CheckParents(roots != null);
            if (seen.Count != transforms.Count) throw new InvalidDataException("Cyclic or disconnected hierarchy.");
            foreach (var pair in components)
                Loss(OmissionKind.Unattached, pair.Value, $"Unattached document {pair.Key} class {pair.Value.ClassId} omitted.");
            scene.Validate();
            return new SceneImport(scene, omissions, links);
        }
    }
}
