// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;

namespace Unilacrum.Yaml
{
    public static partial class SceneYaml
    {
        private const int RootsClass = 1660057539;
        private const string Directives = "%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n";
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private static string F(float value) => value.ToString("R", Invariant);
        private static string Vec(Vector3 v) => $"{{x: {F(v.X)}, y: {F(v.Y)}, z: {F(v.Z)}}}";
        private static string Ref(long id) => "{fileID: " + id.ToString(Invariant) + "}";
        private static string External(UnityAsset asset) =>
            $"{{fileID: {asset.Content!.Documents[0].FileId}, guid: {asset.Guid}, type: 2}}";

        // The first asset is the main file. All paths are relative to its destination directory.
        public static IReadOnlyList<UnityAsset> Export(SceneDocument scene, string fileName) =>
            Export(scene, fileName, omitSettings: false);

        public static IReadOnlyList<UnityAsset> Export(SceneDocument scene, string fileName, bool omitSettings)
        {
            var ext = Path.GetExtension(fileName).ToLowerInvariant();
            if (ext is not (".unity" or ".prefab") || fileName.Contains('/') || fileName.Contains('\\'))
                throw new ArgumentException("Expected a .unity or .prefab file name.", nameof(fileName));
            if (omitSettings && ext != ".prefab")
                throw new ArgumentException("Only prefab export can omit scene settings.", nameof(omitSettings));
            if (ext == ".prefab" && scene.Settings.Count > 0 && !omitSettings)
                throw new NotSupportedException("A prefab cannot contain scene settings. Export .unity or explicitly omit settings.");
            var ordered = scene.Validate();
            if (scene.Materials.Values.Any(m => m.Textures.Count != 0 || m.IsTransparent || m.EmissionColor != null || m.Smoothness.HasValue))
                throw new NotSupportedException("Texture, smoothness, emission and opacity export is unsupported.");
            if (ordered.Any(n => n.LookAt != null || n.Constraints.Count != 0))
                throw new NotSupportedException("Constraint export requires UnityScene.Export.");
            if (ordered.Any(n => n.LegacyPlayer != null))
                throw new NotSupportedException("Legacy animation export requires UnityScene.Export.");
            if (ordered.Any(n => n.Lods.Count != 0))
                throw new NotSupportedException("LOD group export requires UnityScene.Export.");
            if (ordered.Any(n => n.GenericAvatar != null || n.HumanoidAvatar != null))
                throw new NotSupportedException("Avatar export requires UnityScene.Export.");
            if (ordered.Any(n => n.Camera != null))
                throw new NotSupportedException("Embedded camera export requires UnityScene.Export.");
            if (ordered.Any(n => n.Light != null))
                throw new NotSupportedException("Embedded light export requires UnityScene.Export.");
            if (scene.Animations.Count != 0)
                throw new NotSupportedException("Animation export is unsupported.");
            if (ordered.Any(n => n.Deformation != null))
                throw new NotSupportedException("Use UnityScene.Export for skinning and blend shapes. YAML export would lose deformation data.");
            var children = ordered.Where(n => n.PrefabParentFileId == 0).ToLookup(n => n.ParentId);
            var instances = scene.PrefabInstances.ToLookup(p => p.ParentFileId);
            if (ext == ".prefab" && children[null].Count() + instances[0].Count() != 1)
                throw new InvalidDataException("A prefab must have exactly one root.");

            var ids = new Dictionary<string, (long GameObject, long Transform)>();
            var used = new HashSet<long> { 0 };
            foreach (var setting in scene.Settings) used.Add(setting.FileId);
            foreach (var prefab in scene.PrefabInstances)
                foreach (var doc in prefab.Documents) used.Add(doc.FileId);
            foreach (var node in ordered)
            {
                if (node.UnityIds() is { } pair && pair.GameObject != pair.Transform &&
                    !used.Contains(pair.GameObject) && !used.Contains(pair.Transform))
                {
                    used.Add(pair.GameObject);
                    used.Add(pair.Transform);
                    ids.Add(node.Id, pair);
                }
                foreach (var component in node.Components) used.Add(component.FileId);
                used.Add(node.Data.MeshFilterFileId);
                used.Add(node.Data.MeshRendererFileId);
                used.Add(node.Data.MeshColliderFileId);
            }
            long next = 100000;
            long Allocate()
            {
                while (!used.Add(next)) next++;
                return next++;
            }
            long rootsId = used.Add(long.MaxValue) ? long.MaxValue : Allocate();
            foreach (var node in ordered)
                if (!ids.ContainsKey(node.Id)) ids.Add(node.Id, (Allocate(), Allocate()));

            var meshes = scene.Meshes.ToDictionary(p => p.Key, p => WriteMesh(p.Value));
            var resources = scene.Materials;
            var materials = resources.Where(p => p.Value.External == null).ToDictionary(p => p.Key, p => WriteMaterial(p.Value));
            var text = new StringBuilder(Directives);
            void Line(string line) => text.Append(line).Append('\n');
            void Begin(int cls, long id, string name)
            {
                Line(FormattableString.Invariant($"--- !u!{cls} &{id}"));
                Line(name + ":");
                Line("  m_ObjectHideFlags: 0");
            }
            void References(string field, long parent, IEnumerable<SceneNode> nodes)
            {
                var list = nodes.Select(n => ids[n.Id].Transform).ToList();
                foreach (var prefab in instances[parent].OrderBy(p => p.SiblingIndex ?? uint.MaxValue))
                {
                    uint index = prefab.SiblingIndex ?? (uint)list.Count;
                    if (index > list.Count) throw new InvalidDataException("Invalid prefab sibling index.");
                    list.Insert((int)index, prefab.HierarchyLink == 0 ? prefab.FileId : prefab.HierarchyLink);
                }
                Line($"  {field}:" + (list.Count == 0 ? " []" : ""));
                foreach (var child in list) Line("  - " + Ref(child));
            }
            foreach (var node in ordered)
            {
                var (go, tr) = ids[node.Id];
                bool render = node.MeshId.Length > 0;
                long filter = node.Data.MeshFilterFileId;
                long renderer = node.Data.MeshRendererFileId;
                if (render && filter == 0) (filter, renderer) = (Allocate(), Allocate());
                long collider = node.MeshCollider ? node.Data.MeshColliderFileId : 0;
                if (node.MeshCollider && collider == 0) collider = Allocate();
                Begin(1, go, "GameObject");
                Line("  serializedVersion: 6");
                Line("  m_Component:");
                var emitted = new HashSet<long>();
                void Link(long id)
                {
                    if (emitted.Add(id)) Line("  - component: " + Ref(id));
                }
                foreach (long id in node.Data.ComponentOrder)
                    if ((render || (id != filter && id != renderer)) &&
                        (node.MeshCollider || id != node.Data.MeshColliderFileId)) Link(id);
                Link(tr);
                if (render) { Link(filter); Link(renderer); }
                if (collider != 0) Link(collider);
                foreach (var component in node.Components) Link(component.FileId);
                Line("  m_Layer: " + node.Layer.ToString(Invariant));
                Line("  m_Name: " + YamlWriter.Quote(node.Name));
                Line("  m_TagString: " + YamlWriter.Quote(node.Tag));
                Line("  m_StaticEditorFlags: " + node.StaticFlags.ToString(Invariant));
                Line("  m_IsActive: " + (node.Active ? "1" : "0"));
                Begin(4, tr, "Transform");
                Line("  m_GameObject: " + Ref(go));
                Line("  serializedVersion: 2");
                var q = node.LocalRotation;
                Line($"  m_LocalRotation: {{x: {F(q.X)}, y: {F(q.Y)}, z: {F(q.Z)}, w: {F(q.W)}}}");
                Line("  m_LocalPosition: " + Vec(node.LocalPosition));
                Line("  m_LocalScale: " + Vec(node.LocalScale));
                References("m_Children", tr, children[node.Id]);
                Line("  m_Father: " + Ref(node.ParentId == null ? node.PrefabParentFileId : ids[node.ParentId].Transform));
                if (!render) continue;
                Begin(33, filter, "MeshFilter");
                Line("  m_GameObject: " + Ref(go));
                Line("  m_Mesh: " + External(meshes[node.MeshId]));
                Begin(23, renderer, "MeshRenderer");
                Line("  m_GameObject: " + Ref(go));
                Line(node.RendererEnabled ? "  m_Enabled: 1" : "  m_Enabled: 0");
                Line("  m_Materials:");
                foreach (string id in node.MaterialIds)
                    Line("  - " + (resources[id].External is { } link
                        ? FormattableString.Invariant($"{{fileID: {link.FileId}, guid: {link.Guid}, type: {link.Type}}}")
                        : External(materials[id])));
                if (collider != 0)
                {
                    Begin(64, collider, "MeshCollider");
                    Line("  m_GameObject: " + Ref(go));
                    Line("  m_IsTrigger: 0");
                    Line("  m_Enabled: 1");
                    Line("  serializedVersion: 5");
                    Line("  m_Convex: 0");
                    Line("  m_CookingOptions: 30");
                    Line("  m_Mesh: " + External(meshes[node.MeshId]));
                }
            }
            if (ext == ".unity")
            {
                Begin(RootsClass, rootsId, "SceneRoots");
                References("m_Roots", 0, children[null]);
            }

            var content = text.Length == Directives.Length ? null : UnityYamlFile.Parse(text.ToString());
            if (scene.Settings.Count != 0 || scene.PrefabInstances.Count != 0 || ordered.Any(n => n.Components.Count != 0))
            {
                var message = content == null ? new Wire.YamlFile { Major = 1 } :
                    YamlProtobuf.ToMessage(content, includeSource: false);
                if (!omitSettings)
                    for (int i = 0; i < scene.Settings.Count; i++)
                        message.Documents.Insert(i, scene.Settings[i].ToDocument());
                foreach (var node in ordered)
                    foreach (var component in node.Components)
                    {
                        var doc = component.ToDocument();
                        if (!node.UnityIds().HasValue)
                            new SceneComponent(doc).Owner().Scalar = ids[node.Id].GameObject.ToString(Invariant);
                        message.Documents.Add(doc);
                    }
                foreach (var prefab in scene.PrefabInstances)
                    message.Documents.AddRange(prefab.Documents);
                content = YamlProtobuf.FromMessage(message);
            }
            var main = new UnityAsset(fileName, content,
                Meta(scene.AssetGuid.Length == 0 ? Guid.NewGuid().ToString("N") : scene.AssetGuid, ext == ".unity" ? "DefaultImporter" : "PrefabImporter"));
            var assets = new List<UnityAsset> { main };
            assets.AddRange(meshes.Values);
            assets.AddRange(materials.Values);
            return assets.AsReadOnly();
        }

        private static UnityYamlFile Meta(string guid, string importer, int? main = null) =>
            UnityYamlFile.Parse($"fileFormatVersion: 2\nguid: {guid}\n{importer}:\n  externalObjects: {{}}\n" +
                (main.HasValue ? $"  mainObjectFileID: {main.Value}\n" : "") + "  userData: \n");

        private static UnityAsset Resource(string extension, int id, string header, string fields, string? displayName = null)
        {
            var guid = Guid.NewGuid().ToString("N");
            var name = (extension == ".mat" ? "Material-" : "Mesh-") + guid;
            var body = header + "  m_Name: " + (displayName == null ? name : YamlWriter.Quote(displayName)) + "\n" + fields;
            return new UnityAsset(name + extension, UnityYamlFile.Parse(Directives + body),
                Meta(guid, "NativeFormatImporter", id));
        }

        private static UnityAsset WriteMaterial(SceneMaterial material)
        {
            var c = material.BaseColor;
            return Resource(".mat", 2100000,
                "--- !u!21 &2100000\nMaterial:\n  serializedVersion: 8\n",
                "  m_Shader: {fileID: 10755, guid: 0000000000000000f000000000000000, type: 0}\n" +
                "  m_CustomRenderQueue: -1\n  m_SavedProperties:\n    serializedVersion: 3\n    m_Colors:\n" +
                $"    - _Color: {{r: {F(c.X)}, g: {F(c.Y)}, b: {F(c.Z)}, a: 1}}\n");
        }
    }
}
