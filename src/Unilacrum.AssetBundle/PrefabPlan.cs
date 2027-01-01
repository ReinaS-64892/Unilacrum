// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Unilacrum.AssetBundle
{
    public enum BundleTarget { StandaloneLinux64, StandaloneWindows64, Android, iOS }

    internal static class BundleTargets
    {
        internal static bool IsMobile(this BundleTarget target) => target is BundleTarget.Android or BundleTarget.iOS;

        internal static int PlatformId(this BundleTarget target) => target switch
        {
            BundleTarget.StandaloneLinux64 => 24,
            BundleTarget.StandaloneWindows64 => 19,
            BundleTarget.Android => 13,
            BundleTarget.iOS => 9,
            _ => throw new ArgumentOutOfRangeException(nameof(target))
        };
    }
    public enum BundleCompression
    {
        None, Lz4, Lz4HC,
        /// <summary>Use the managed LZMA encoder.</summary>
        Lzma,
        /// <summary>Require an installed 7-Zip encoder and use maximum LZ4HC for the directory.</summary>
        Lzma7Zip,
        /// <summary>Prefer 7-Zip and use managed LZMA when absent or disabled with ULAC_7ZIP=managed.</summary>
        LzmaAuto,
        /// <summary>Prefer fast 7-Zip settings for local iteration, falling back to managed LZMA.</summary>
        LzmaFast,
        /// <summary>Use the normal dictionary and match settings with two 7-Zip threads when available.</summary>
        LzmaParallel
    }

    // A path is unique only within its file. File zero is the bundle itself.
    internal readonly struct PlayerReference
    {
        internal readonly long Path;
        internal readonly int File;
        internal PlayerReference(long path, int file) => (Path, File) = (path, file);
        public static implicit operator PlayerReference(long path) => new(path, 0);
    }

    // Local IDs are allocated per build. Zero denotes null; one is reserved for the bundle.
    public sealed class NodeReferences
    {
        public long GameObject { get; }
        public long Transform { get; }
        public long ParentTransform { get; }
        public long SkinnedMeshRenderer { get; }
        public long MeshFilter { get; }
        internal PlayerReference FilterReference { get; }
        public long FilterMesh => FilterReference.Path;
        public long MeshRenderer { get; }
        public long MeshCollider { get; }
        public long Camera { get; }
        public long Light { get; }
        internal PlayerReference MeshReference { get; }
        public long Mesh => MeshReference.Path;
        public IReadOnlyList<long> MaterialSlots { get; }
        public long Material => MaterialSlots.Count == 0 ? 0 : MaterialSlots[0];

        internal NodeReferences(long gameObject, long parent, PlayerReference mesh, long[] materialSlots,
            bool collider, bool skinned, long camera, long light, PlayerReference retainedMesh)
        {
            Camera = camera;
            Light = light;
            GameObject = gameObject;
            Transform = gameObject + 1;
            ParentTransform = parent;
            MaterialSlots = Array.AsReadOnly(materialSlots);
            if (skinned)
            {
                FilterReference = retainedMesh;
                long component = gameObject + 2;
                if (retainedMesh.Path != 0) MeshFilter = component++;
                if (collider) MeshCollider = component++;
                SkinnedMeshRenderer = component;
                MeshReference = mesh;
            }
            else if (mesh.Path != 0)
            {
                MeshFilter = gameObject + 2;
                FilterReference = mesh;
                MeshRenderer = gameObject + 3;
                if (collider) MeshCollider = gameObject + 4;
                MeshReference = mesh;
            }
        }
    }

    // Allocation can also cover resources beyond the minimal writer profile.
    public sealed class PrefabPlan
    {
        internal const string Version = "6000.0.67f1";
        public string UnityVersion => Version;
        public BundleTarget Target { get; }
        public long BundleId => 1;
        internal long NextPath { get; }
        internal ComponentPlan Components { get; }
        internal bool IsAvatar { get; }
        internal IReadOnlyDictionary<string, long> ComponentMeshes { get; }
        internal IReadOnlyList<long> DefaultMeshIds { get; }
        internal int BuiltinExtraFile => DefaultMeshIds.Count == 0 ? 1 : 2;
        readonly Dictionary<string, long> defaultMeshes = new();

        internal PlayerReference ComponentReference(SnapshotField field) =>
            field.TypeName == "PPtr<Mesh>" && defaultMeshes.TryGetValue(field.GetValue<string>(), out var path)
                ? new PlayerReference(path, 1) : Components.Resolve(this, field);
        internal IReadOnlyDictionary<string, AudioAsset> Audio { get; }
        internal IReadOnlyDictionary<string, RenderTargetAsset> RenderTargets { get; }
        internal PlaybackPlan Playback { get; }
        public IReadOnlyDictionary<string, NodeReferences> Nodes { get; }
        public IReadOnlyDictionary<string, long> Meshes { get; }
        public IReadOnlyDictionary<string, long> Textures { get; }
        public IReadOnlyDictionary<string, long> Materials { get; }

        public PrefabPlan(SceneDocument scene, BundleTarget target) : this(scene, target, false) { }

        internal PrefabPlan(SceneDocument scene, BundleTarget target, bool allowAvatarRoot)
        {
            if (!Enum.IsDefined(typeof(BundleTarget), target))
                throw new ArgumentOutOfRangeException(nameof(target));
            Target = target;
            IsAvatar = allowAvatarRoot;
            var ordered = scene.Validate();
            if (scene.Materials.Values.Any(m => m.External != null))
                throw new NotSupportedException("External materials require a resolver.");
            var images = scene.Textures;
            var avatar = allowAvatarRoot ? ordered.FirstOrDefault(n => n.ParentId == null) : null;
            foreach (var material in scene.Materials.Values)
            {
                bool captured = avatar?.Snapshots.ContainsKey("AvatarMaterial." + material.Id) == true;
                if (material.Textures.Count(t => t.IsNormalMap) > 1 || material.Textures.Select(t => t.Property).Distinct().Count() != material.Textures.Count)
                    throw new NotSupportedException("Expected one texture per material property.");
                foreach (var binding in material.Textures)
                {
                    if ((!captured && !binding.IsNormalMap && binding.Property is not ("DiffuseColor" or "EmissiveColor")) ||
                        binding.MaterialUVTransform.M12 != 0 || binding.MaterialUVTransform.M21 != 0)
                        throw new NotSupportedException("Expected a diffuse, normal or emission texture with UV scale and offset.");
                    if (!images.ContainsKey(binding.Id))
                        throw new NotSupportedException($"Supply pixels for '{binding.Id}' using SceneDocument.AddTexture.");
                }
            }
            if (ordered.Any(n => n.LegacyPlayer != null))
                throw new NotSupportedException("Legacy animation export requires UnityScene.Export.");
            if (ordered.Any(n => n.Lods.Count != 0))
                throw new NotSupportedException("LOD group export requires UnityScene.Export.");
            if (!allowAvatarRoot && ordered.Any(n => n.GenericAvatar != null || n.HumanoidAvatar != null))
                throw new NotSupportedException("An Animator rig requires an avatar profile.");
            if (scene.Animations.Count != 0)
                throw new NotSupportedException("Animation export is unsupported.");
            if (scene.Settings.Count != 0 || scene.PrefabInstances.Count != 0)
                throw new NotSupportedException("Scene settings and prefab instances are not supported.");
            if (ordered.Count(n => n.ParentId == null) != 1)
                throw new InvalidDataException("Expected exactly one prefab root.");

            var nodes = new Dictionary<string, NodeReferences>();
            var meshes = new Dictionary<string, long>();
            var materials = new Dictionary<string, long>();
            long next = BundleId + 1;
            long Resource(Dictionary<string, long> table, string id)
            {
                if (id.Length == 0) return 0;
                if (!table.TryGetValue(id, out var value)) table.Add(id, value = next++);
                return value;
            }

            var geometry = scene.Meshes;
            bool DefaultMesh(string id, out long path)
            {
                if (defaultMeshes.TryGetValue(id, out path)) return true;
                if (id.Length == 0 || avatar == null ||
                    !avatar.Snapshots.TryGetValue("AvatarMesh." + id, out var snapshot) ||
                    snapshot.Fields.SingleOrDefault(f => f.Name == "defaultResourceId") is not { } field)
                    return false;
                if (snapshot.TypeName != "Mesh" || snapshot.Fields.Count != 1 || field.TypeName != "long" ||
                    field.Value is not long local || local is not (10202 or 10206 or 10207 or 10208 or 10209 or 10210) ||
                    geometry[id].Vertices.Count != 0 || geometry[id].SubMeshIndexCounts.Count != 1)
                    throw new InvalidDataException("Invalid default mesh resource.");
                defaultMeshes.Add(id, path = local);
                return true;
            }
            PlayerReference MeshReference(string id, SceneDeformation? skin = null)
            {
                if (!DefaultMesh(id, out var path))
                    return skin == null ? Resource(meshes, id) : next++;
                if (skin != null && (skin.Bones.Count != 0 || skin.Frames.Count != 0))
                    throw new InvalidDataException("A default mesh cannot contain custom deformation data.");
                return new PlayerReference(path, 1);
            }

            var resources = scene.Materials;
            long[] MaterialSlots(SceneNode node)
            {
                // Scene meshes assign one material per submesh. A captured Renderer can
                // have extra passes on its last submesh, or fewer slots than submeshes.
                if (!allowAvatarRoot || !node.Snapshots.TryGetValue("Renderer.materials", out var renderer))
                    return node.MaterialIds.Select(id => Resource(materials, id)).ToArray();
                if (node.MeshId.Length == 0 || renderer.Fields.Count != 1 ||
                    renderer.Fields[0] is not { Name: "m_Materials", ElementType: "PPtr<Material>" } slots)
                    throw new InvalidDataException($"Invalid material slots on '{node.Id}'.");
                return slots.Children.Select(slot =>
                {
                    if (!slot.IsReference || slot.TypeName != slots.ElementType || slot.Value is not string id ||
                        (id.Length != 0 && !resources.ContainsKey(id)))
                        throw new InvalidDataException($"Unresolved renderer material on '{node.Id}'.");
                    return Resource(materials, id);
                }).ToArray();
            }

            foreach (var node in ordered)
            {
                if (node.LinkedRendering != null || node.Components.Count != 0)
                    throw new NotSupportedException($"Unsupported component on '{node.Id}'.");
                long parent = node.ParentId == null ? 0 : nodes[node.ParentId].Transform;
                long gameObject = next;
                bool skinned = node.Deformation is { StaticMeshBounds: null };
                next += skinned ? 3 : node.MeshId.Length == 0 ? 2 : 4;
                if (node.MeshCollider) next++;
                if (node.RetainedMeshFilterId.Length != 0) next++;
                long camera = node.Camera == null ? 0 : next++;
                long light = node.Light == null ? 0 : next++;
                // Bind poses, weights and morphs belong to a node in the scene and to a mesh in the bundle.
                var mesh = MeshReference(node.MeshId, node.Deformation);
                nodes.Add(node.Id, new NodeReferences(gameObject, parent, mesh,
                    MaterialSlots(node), node.MeshCollider, skinned, camera, light,
                    MeshReference(node.RetainedMeshFilterId)));
            }
            Components = new ComponentPlan(ordered, nodes, allowAvatarRoot, ref next);
            var targets = new Dictionary<string, RenderTargetAsset>();
            if (avatar != null)
                foreach (var snapshot in avatar.Snapshots.Values)
                    if (snapshot.Key.StartsWith("AvatarRenderTexture.", StringComparison.Ordinal))
                    {
                        if (images.ContainsKey(snapshot.Key)) throw new InvalidDataException("Ambiguous texture key.");
                        targets.Add(snapshot.Key, new RenderTargetAsset(snapshot, next++));
                    }
            RenderTargets = targets;
            var textures = new Dictionary<string, long>();
            var deformed = ordered.Where(n => n.Deformation != null).ToLookup(n => n.MeshId);
            var componentMeshes = new Dictionary<string, long>();
            foreach (var field in Components.Resources())
            {
                if (!field.IsReference) throw new InvalidDataException($"Expected a component resource at {field.Name}.");
                string id = field.GetValue<string>();
                if (id.Length == 0) continue;
                if (field.TypeName is ("PPtr<Texture>" or "PPtr<RenderTexture>") && targets.ContainsKey(id)) continue;
                if (field.TypeName == "PPtr<Mesh>" && geometry.ContainsKey(id))
                {
                    if (DefaultMesh(id, out _)) continue;
                    // The same Unity mesh can be used for a skin and particles.
                    // If several node-specific deformations share the geometry,
                    // there is no unique skin to select. Keep the plain mesh.
                    var candidates = deformed[id];
                    componentMeshes[id] = !meshes.ContainsKey(id) && candidates.Count() == 1
                        ? nodes[candidates.First().Id].Mesh : Resource(meshes, id);
                    continue;
                }
                var table = field.TypeName switch
                {
                    "PPtr<Material>" when resources.ContainsKey(id) => materials,
                    "PPtr<Texture2D>" or "PPtr<Texture>" when images.ContainsKey(id) => textures,
                    _ => throw new InvalidDataException($"Unresolved component resource at {field.Name} ({id}).")
                };
                Resource(table, id);
            }
            ComponentMeshes = componentMeshes;
            DefaultMeshIds = defaultMeshes.Values.Distinct().OrderBy(id => id).ToArray();
            Playback = new PlaybackPlan(avatar, ref next);
            foreach (var material in Playback.AnimatedMaterials())
            {
                string id = material.GetValue<string>();
                if (!material.IsReference || material.TypeName != "PPtr<Material>" ||
                    id.Length > 0 && !resources.ContainsKey(id))
                    throw new InvalidDataException("Unresolved material in an animation clip.");
                Resource(materials, id);
            }
            foreach (string id in materials.Keys)
                foreach (var binding in resources[id].Textures) Resource(textures, binding.Id);
            var audio = new Dictionary<string, AudioAsset>();
            if (avatar != null)
                foreach (var snapshot in avatar.Snapshots.Values)
                    if (snapshot.Key.StartsWith("AvatarAudio.", StringComparison.Ordinal))
                        audio.Add(snapshot.Key, new AudioAsset(snapshot, next++));
            Audio = audio;
            foreach (var menu in Playback.All.Where(item => item.Data.TypeName == "VRCExpressionsMenu"))
            {
                void Icon(SnapshotField field)
                {
                    string id = field.GetValue<string>();
                    if (id.Length != 0 && !images.ContainsKey(id)) throw new InvalidDataException("Missing menu icon.");
                    Resource(textures, id);
                }
                foreach (var control in menu.Data["controls"].Children)
                {
                    Icon(control["icon"]);
                    foreach (var label in control["labels"].Children) Icon(label["icon"]);
                }
            }
            NextPath = next;
            Textures = new System.Collections.ObjectModel.ReadOnlyDictionary<string, long>(textures);
            Nodes = new System.Collections.ObjectModel.ReadOnlyDictionary<string, NodeReferences>(nodes);
            Meshes = new System.Collections.ObjectModel.ReadOnlyDictionary<string, long>(meshes);
            Materials = new System.Collections.ObjectModel.ReadOnlyDictionary<string, long>(materials);
        }
    }
}
