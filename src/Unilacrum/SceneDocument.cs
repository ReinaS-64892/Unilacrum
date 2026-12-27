// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Google.Protobuf.Collections;

namespace Unilacrum
{
    /// <summary>Generic Animator avatar built from the owning node and its descendants.</summary>
    public sealed class SceneGenericAvatar
    {
        public string Name { get; }
        public string RootMotionTransform { get; }

        public bool CullUpdateTransforms { get; }

        public SceneGenericAvatar(string name, string rootMotionTransform = "", bool cullUpdateTransforms = false)
        {
            if (string.IsNullOrEmpty(name) || name.Contains('\0') || rootMotionTransform == null ||
                rootMotionTransform.Contains('\0')) throw new InvalidDataException("Invalid generic avatar name or motion node.");
            Name = name;
            RootMotionTransform = rootMotionTransform;
            CullUpdateTransforms = cullUpdateTransforms;
        }
    }

    public sealed partial class SceneNode
    {
        internal readonly Wire.Node Data;
        internal SceneNode(SceneDocument scene, Wire.Node data)
        {
            Scene = scene;
            Data = data;
            Deformation = SceneDeformation.FromWire(data.Deformation);
            foreach (var snapshot in data.Snapshots)
                if (!snapshots.TryAdd(snapshot.Key, new ObjectSnapshot(snapshot)))
                    throw new InvalidDataException($"Duplicate snapshot '{snapshot.Key}'.");
            if (data.Constraints.Count != 0)
                Constraints = Array.AsReadOnly(data.Constraints.Select(SceneConstraint.FromWire).ToArray());
            if (data.Lods.Count > 8) throw new InvalidDataException("Too many LOD levels.");
            if (data.Lods.Count != 0)
                Lods = Array.AsReadOnly(data.Lods.Select(l => new SceneLod(l.Height, l.RendererIds)).ToArray());
            Components = components.AsReadOnly();
            foreach (var doc in data.Components) components.Add(new SceneComponent(doc, scene));
        }
        /// <summary>Null keeps the full hierarchy. An empty list optimizes without extra exposed transforms.</summary>
        public IReadOnlyList<string>? OptimizedHierarchyPaths
        {
            get => Data.HierarchyOptimization is { } settings ? Array.AsReadOnly(settings.ExposedPaths.ToArray()) : null;
            set => Data.HierarchyOptimization = value == null ? null : new Wire.HierarchyOptimization
                { ExposedPaths = { value } };
        }

        public string Id => Data.Id;
        public bool Active
        {
            get => !Data.HasActive || Data.Active;
            set { if (value) Data.ClearActive(); else Data.Active = false; }
        }
        public string Tag
        {
            get => Data.HasTag ? Data.Tag : "Untagged";
            set { if (value == "Untagged") Data.ClearTag(); else Data.Tag = value; }
        }
        public int Layer { get => Data.Layer; set => Data.Layer = value; }
        public uint StaticFlags { get => Data.StaticFlags; set => Data.StaticFlags = value; }

        /// <summary>Generic CopyFromOther importer source. Does not create an Animator.</summary>
        public ResourceReference? GenericAvatarSource => Data.GenericAvatarSource is { } source
            ? ReadAvatarSource(source) : null;

        private static ResourceReference ReadAvatarSource(Wire.AvatarSource source)
        {
            var link = new ResourceReference(ComponentValue.Reference(source.FileId, source.Guid, source.Type));
            if (link.IsNull || link.IsLocal || source.Type < 0)
                throw new InvalidDataException("Invalid avatar source.");
            return link;
        }

        public void SetGenericAvatarSource(string guid, long fileId, int type = 3)
        {
            var source = new Wire.AvatarSource { Guid = guid, FileId = fileId, Type = type };
            ReadAvatarSource(source);
            Data.GenericAvatarSource = source;
        }

        public void ClearGenericAvatarSource() => Data.GenericAvatarSource = null;

        public SceneGenericAvatar? GenericAvatar
        {
            get => Data.GenericAvatar is { } a ? new SceneGenericAvatar(a.Name, a.RootMotionTransform, a.CullUpdateTransforms) : null;
            set => Data.GenericAvatar = value == null ? null : new Wire.GenericAvatar
                { Name = value.Name, RootMotionTransform = value.RootMotionTransform,
                    CullUpdateTransforms = value.CullUpdateTransforms };
        }

        public string MeshId { get => Data.MeshId; set => Data.MeshId = value; }
        /// <summary>Separate mesh retained by a MeshFilter on a skinned renderer node.</summary>
        public string RetainedMeshFilterId { get => Data.RetainedMeshFilterId; set => Data.RetainedMeshFilterId = value; }
        /// <summary>Use the MeshFilter or the unskinned base shape for a non-convex MeshCollider.</summary>
        public bool MeshCollider { get => Data.MeshCollider; set => Data.MeshCollider = value; }
        /// <summary>Enabled state of the embedded mesh renderer, independent of GameObject activity.</summary>
        public bool RendererEnabled
        {
            get => !Data.HasRendererEnabled || Data.RendererEnabled;
            set { if (value) Data.ClearRendererEnabled(); else Data.RendererEnabled = false; }
        }
        public string MaterialId
        {
            get => Data.MaterialId;
            set
            {
                Data.MaterialId = value;
                Data.ExtraMaterialIds.Clear();
            }
        }

        public IReadOnlyList<string> MaterialIds
        {
            get
            {
                if (Data.MaterialId.Length == 0 && Data.ExtraMaterialIds.Count == 0)
                    return Array.Empty<string>();
                var ids = new string[1 + Data.ExtraMaterialIds.Count];
                ids[0] = Data.MaterialId;
                Data.ExtraMaterialIds.CopyTo(ids, 1);
                return Array.AsReadOnly(ids);
            }
        }

        public void SetMaterials(IEnumerable<string> materialIds)
        {
            var ids = materialIds.ToArray();
            foreach (var id in ids)
                if (string.IsNullOrWhiteSpace(id))
                    throw new InvalidDataException($"Empty material ID on '{Id}'.");
            MaterialId = ids.Length == 0 ? "" : ids[0];
            for (int i = 1; i < ids.Length; i++) Data.ExtraMaterialIds.Add(ids[i]);
        }

        public string Name { get => Data.Name; set => Data.Name = value; }
        public string? ParentId => Data.ParentId.Length == 0 ? null : Data.ParentId;

        private static Vector3 Vector(RepeatedField<float> v, Vector3 fallback) =>
            v.Count == 0 ? fallback : v.Count == 3 ? new Vector3(v[0], v[1], v[2])
            : throw new InvalidDataException("Expected xyz.");

        private static void Set(RepeatedField<float> v, Vector3 value)
        {
            v.Clear();
            v.Add(value.X);
            v.Add(value.Y);
            v.Add(value.Z);
        }

        public Vector3 LocalPosition
        {
            get => Vector(Data.Position, Vector3.Zero);
            set => Set(Data.Position, value);
        }

        public Vector3 LocalScale
        {
            get => Vector(Data.Scale, Vector3.One);
            set => Set(Data.Scale, value);
        }

        public Quaternion LocalRotation
        {
            get
            {
                var q = Data.Rotation;
                return q.Count == 0 ? Quaternion.Identity :
                    q.Count == 4 ? new Quaternion(q[0], q[1], q[2], q[3]) :
                    throw new InvalidDataException("Expected xyzw.");
            }
            set
            {
                Set(Data.Rotation, new Vector3(value.X, value.Y, value.Z));
                Data.Rotation.Add(value.W);
            }
        }
    }

    public sealed partial class SceneDocument
    {
        // Keep the parsed messages so unknown fields survive edits and re-encoding.
        internal readonly Wire.Manifest Manifest;
        internal readonly Wire.Scene Data;
        private readonly List<SceneNode> nodes = new();
        public IReadOnlyList<SceneNode> Nodes { get; }
        public string SourceUnityVersion
        {
            get => Manifest.SourceUnityVersion;
            set => Manifest.SourceUnityVersion = value;
        }

        public SceneDocument() : this(new Wire.Manifest { Major = 1, Kind = "scene" }, new Wire.Scene()) { }

        internal SceneDocument(Wire.Manifest manifest, Wire.Scene data)
        {
            Manifest = manifest;
            Data = data;
            foreach (var schema in data.Behaviours) IndexSchema(schema);
            LoadResources();
            Settings = settings.AsReadOnly();
            foreach (var setting in data.Settings) settings.Add(new SceneSetting(setting));
            PrefabInstances = prefabs.AsReadOnly();
            foreach (var item in data.PrefabInstances) prefabs.Add(new ScenePrefabInstance(item));
            foreach (var node in data.Nodes) nodes.Add(new SceneNode(this, node));
            Nodes = nodes.AsReadOnly();
            Animations = animations.AsReadOnly();
            LoadAnimations();
        }

        public SceneNode AddNode(string id, string name, string? parentId = null)
        {
            var data = new Wire.Node { Id = id, Name = name, ParentId = parentId ?? "" };
            var node = new SceneNode(this, data);
            Data.Nodes.Add(data);
            nodes.Add(node);
            Track(node);
            return node;
        }

        // Breadth-first traversal also validates forward references without recursion.
        public IReadOnlyList<SceneNode> Validate()
        {
            if (Data.Behaviours.Count != 0 && Manifest.Minor < 6) Manifest.Minor = 6;
            ValidateResources();
            ValidateComponents();
            var ids = new HashSet<string>();
            var children = new Dictionary<string, List<SceneNode>>();
            var ordered = new List<SceneNode>();
            foreach (var node in nodes)
            {
                if (string.IsNullOrWhiteSpace(node.Id) || !ids.Add(node.Id))
                    throw new InvalidDataException($"Empty or duplicate ID '{node.Id}'.");
                if (node.Data.HierarchyOptimization is { } optimization)
                {
                    if (node.GenericAvatar == null && node.HumanoidAvatar == null)
                        throw new InvalidDataException("Hierarchy optimization requires a local Animator avatar.");
                    if (optimization.ExposedPaths.Any(path => path.Contains('\0')))
                        throw new InvalidDataException("Invalid exposed transform path.");
                    if (Manifest.Minor < 62) Manifest.Minor = 62;
                }
                if (node.Data.Snapshots.Count != 0 && Manifest.Minor < 70) Manifest.Minor = 70;
                if (Manifest.Minor < 71 && node.Data.Snapshots.Any(s => s.MonoScriptAssemblyName.Length != 0))
                    Manifest.Minor = 71;
                if (node.Layer is < 0 or > 31 || string.IsNullOrWhiteSpace(node.Tag))
                    throw new InvalidDataException($"Invalid layer or tag on '{node.Id}'.");
                if (Manifest.Minor < 3 && (!node.Active || node.Layer != 0 || node.Tag != "Untagged" || node.StaticFlags != 0))
                    Manifest.Minor = 3;
                if (!Finite(node.LocalPosition) || !Finite(node.LocalScale) ||
                    !(Math.Abs(node.LocalRotation.LengthSquared() - 1) <= 0.0001f))
                    throw new InvalidDataException($"Invalid transform on '{node.Id}'.");
                if (node.ParentId is string parent)
                {
                    if (!children.TryGetValue(parent, out var list))
                        children[parent] = list = new List<SceneNode>();
                    list.Add(node);
                }
                else ordered.Add(node);
            }
            foreach (var parent in children.Keys)
                if (!ids.Contains(parent)) throw new InvalidDataException($"Missing parent '{parent}'.");
            for (int i = 0; i < ordered.Count; i++)
                if (children.TryGetValue(ordered[i].Id, out var list)) ordered.AddRange(list);
            if (ordered.Count != nodes.Count) throw new InvalidDataException("Hierarchy cycle.");
            foreach (var node in nodes)
            {
                foreach (var constraint in node.Constraints)
                {
                    if (constraint.Sources.Any(s => !ids.Contains(s.NodeId)))
                        throw new InvalidDataException($"Missing constraint source on '{node.Id}'.");
                    if (constraint.Aim is { WorldUpId: { Length: > 0 } } settings && !ids.Contains(settings.WorldUpId))
                        throw new InvalidDataException($"Missing world up object on '{node.Id}'.");
                    uint minor = constraint.Parent != null || constraint.Aim != null ? 50u : 49u;
                    if (Manifest.Minor < minor) Manifest.Minor = minor;
                }
                if (node.LookAt is not { } aim) continue;
                if (!ids.Contains(aim.TargetId) || (aim.UpId.Length != 0 && !ids.Contains(aim.UpId)))
                    throw new InvalidDataException($"Missing look-at reference on '{node.Id}'.");
                if (Manifest.Minor < 48) Manifest.Minor = 48;
            }
            ValidatePrefabs();
            ValidateDeformations(ids);
            if (nodes.Any(n => n.Lods.Count != 0))
            {
                var renderers = new HashSet<string>(nodes.Where(n => n.MeshId.Length != 0).Select(n => n.Id));
                foreach (var level in nodes.SelectMany(n => n.Lods))
                    foreach (var id in level.RendererIds)
                        if (!renderers.Contains(id)) throw new InvalidDataException($"Missing LOD renderer '{id}'.");
                if (Manifest.Minor < 46) Manifest.Minor = 46;
            }
            ValidateAnimations();
            return ordered;
        }

        private static bool Finite(Vector3 v) =>
            float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    }
}
