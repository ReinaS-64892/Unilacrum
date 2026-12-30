// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Unilacrum.AssetBundle
{
    internal sealed class ComponentPlan
    {
        internal sealed class Instance
        {
            internal readonly ObjectSnapshot Snapshot;
            internal readonly ComponentLayout Layout;
            internal readonly long Owner, Path;

            internal Instance(ObjectSnapshot snapshot, long owner, long path)
            {
                Snapshot = snapshot;
                Layout = ComponentLayout.For(snapshot);
                Owner = owner;
                Path = path;
            }

            internal bool Enabled => Snapshot.Fields.FirstOrDefault() is
                { Name: "m_Enabled", TypeName: "bool", Value: bool enabled } ? enabled :
                throw new InvalidDataException($"Missing m_Enabled on {Snapshot.Key}.");
        }

        readonly Dictionary<string, Instance> instances = new();
        readonly List<Instance> all = new();
        internal IReadOnlyList<Instance> All => all;
        internal readonly ILookup<long, Instance> ByOwner;
        internal readonly ComponentLayout[] Scripts;
        internal readonly Dictionary<string, long> ChildRigs = new();
        internal readonly IReadOnlyDictionary<string, ConstraintAnchor> Anchors;

        internal static long[] Order(ObjectSnapshot snapshot, IReadOnlyList<(string Key, long Path)> components)
        {
            if (snapshot.TypeName != "GameObject" || snapshot.Fields.Count != 1 ||
                snapshot.Fields[0] is not { Name: "m_Component", ElementType: "PPtr<Component>" } list ||
                list.Children.Count != components.Count || components.Count == 0)
                throw new InvalidDataException("Invalid captured component list.");
            var paths = components.ToDictionary(pair => pair.Key, pair => pair.Path, StringComparer.Ordinal);
            var ordered = new long[components.Count];
            for (int i = 0; i < ordered.Length; i++)
            {
                var field = list.Children[i];
                if (!field.IsReference || field.TypeName != list.ElementType || field.Value is not string key ||
                    (i == 0 && key != "Transform") || !paths.Remove(key, out ordered[i]))
                    throw new InvalidDataException("Missing, repeated or unknown component in the captured order.");
            }
            return ordered;
        }

        internal ComponentPlan(IEnumerable<SceneNode> nodes, IReadOnlyDictionary<string, NodeReferences> paths,
            bool avatar, ref long next)
        {
            var anchors = new Dictionary<string, ConstraintAnchor>();
            Anchors = anchors;
            foreach (var node in nodes)
            {
                long owner = paths[node.Id].GameObject;
                bool hasRig = node.ParentId != null && (node.GenericAvatar != null || node.HumanoidAvatar != null);
                if (hasRig)
                {
                    if (!node.Snapshots.ContainsKey("Animator.avatar"))
                        throw new InvalidDataException("Missing child Animator.avatar snapshot.");
                    ChildRigs.Add(node.Id, next++);
                }
                bool animator = false;
                foreach (var constraint in node.Constraints)
                    all.Add(new Instance(ComponentLayout.ConstraintSnapshot(constraint, null, all.Count), owner, next++));
                if (node.LookAt is { } lookAt)
                    all.Add(new Instance(ComponentLayout.ConstraintSnapshot(null, lookAt, all.Count), owner, next++));
                foreach (var snapshot in node.Snapshots.Values)
                {
                    if (snapshot.Key.StartsWith("AvatarConstraintSource.", StringComparison.Ordinal))
                    {
                        if (!avatar || node.ParentId != null || paths.ContainsKey(snapshot.Key))
                            throw new InvalidDataException("Expected a distinct constraint source on the avatar root.");
                        anchors.Add(snapshot.Key, new ConstraintAnchor(snapshot, next));
                        next += 2;
                        continue;
                    }
                    if (!snapshot.Key.StartsWith("AvatarComponent.", StringComparison.Ordinal)) continue;
                    if (!avatar) throw new NotSupportedException("Avatar components require an avatar profile.");
                    var instance = new Instance(snapshot, owner, next++);
                    if (instance.Layout.ClassId == 95)
                    {
                        if (node.ParentId == null || animator ||
                            snapshot["m_Avatar"].GetValue<string>() != (hasRig ? node.Id : ""))
                            throw new InvalidDataException("Expected a child Animator referencing its own rig.");
                        animator = true;
                    }
                    if (instance.Layout.ClassId == 20 && node.Camera != null ||
                        instance.Layout.ClassId == 108 && node.Light != null)
                        throw new InvalidDataException("Ambiguous camera or light on the same node.");
                    if (paths.ContainsKey(snapshot.Key) || !instances.TryAdd(snapshot.Key, instance))
                        throw new InvalidDataException($"Ambiguous component key {snapshot.Key}.");
                    all.Add(instance);
                }
                if (hasRig && !animator) throw new InvalidDataException("Missing Animator for child rig.");
            }
            ConstraintAnchor.Connect(anchors);
            ByOwner = All.ToLookup(i => i.Owner);
            foreach (var group in ByOwner)
            {
                int bodies = group.Count(i => i.Layout.ClassId == 54);
                if (bodies > 1 || bodies == 0 && group.Any(i => i.Layout.ClassId == 145))
                    throw new InvalidDataException("Expected one Rigidbody on a joint owner.");
                int particles = group.Count(i => i.Layout.ClassId == 198);
                int renderers = group.Count(i => i.Layout.ClassId == 199);
                if (particles > 1 || renderers > particles)
                    throw new InvalidDataException("Expected a single particle system for its renderer.");
            }
            Scripts = All.Select(i => i.Layout).Where(l => l.Managed).Distinct().ToArray();
            if (Scripts.GroupBy(s => s.Identity.Name).Any(g => g.Count() > 1))
                throw new InvalidDataException("Inconsistent script layouts in the same avatar.");
        }

        internal IEnumerable<SnapshotField> Resources()
        {
            foreach (var c in All)
            {
                if (c.Layout.ClassId == 20) yield return c.Snapshot["m_TargetTexture"];
                else if (c.Layout.ClassId == 108) yield return c.Snapshot["m_Cookie"];
                else if (c.Layout.ClassId == 198)
                {
                    foreach (var module in c.Snapshot.Fields.Where(f => f.Name == "ShapeModule"))
                        foreach (var field in module.Children)
                            if (field.Name is "m_Mesh" or "m_Texture") yield return field;
                }
                else if (c.Layout.ClassId == 199)
                {
                    foreach (var field in c.Snapshot.Fields)
                        if (field.Name == "m_Materials")
                        {
                            foreach (var slot in field.Children) yield return slot;
                        }
                        else if (field.Name is "m_Mesh" or "m_Mesh1" or "m_Mesh2" or "m_Mesh3") yield return field;
                }
            }
        }

        // The capture uses node IDs for unique node properties, and a separate
        // instance key for components which can occur more than once per owner.
        internal long Resolve(PrefabPlan plan, SnapshotField field)
        {
            string id = field.GetValue<string>();
            if (id.Length == 0) return 0;
            long path = 0;
            if (field.TypeName == "PPtr<Material>") plan.Materials.TryGetValue(id, out path);
            else if ((field.TypeName is "PPtr<Transform>" or "PPtr<$Transform>") && Anchors.TryGetValue(id, out var anchor))
                return anchor.Transform;
            else if (field.TypeName == "PPtr<$RuntimeAnimatorController>")
                return plan.Playback.Link(field, "$RuntimeAnimatorController");
            else if (field.TypeName == "PPtr<Avatar>") ChildRigs.TryGetValue(id, out path);
            else if (field.TypeName == "PPtr<Mesh>") plan.ComponentMeshes.TryGetValue(id, out path);
            else if (field.TypeName is ("PPtr<RenderTexture>" or "PPtr<Texture>") &&
                plan.RenderTargets.TryGetValue(id, out var surface))
                return surface.Path;
            else if (field.TypeName is "PPtr<Texture2D>" or "PPtr<Texture>") plan.Textures.TryGetValue(id, out path);
            else if (field.TypeName is "PPtr<$AudioClip>" or "PPtr<AudioClip>" or "PPtr<AudioResource>")
            {
                if (plan.Audio.TryGetValue(id, out var audio)) path = audio.Path;
            }
            else if (instances.TryGetValue(id, out var instance))
            {
                bool matches = (field.TypeName, instance.Snapshot.TypeName) switch
                {
                    ("PPtr<$AudioSource>", "AudioSource") => true,
                    ("PPtr<Component>", "BoxCollider" or "CapsuleCollider" or "SphereCollider") => true,
                    ("PPtr<CapsuleCollider>", "CapsuleCollider") => true,
                    ("PPtr<SphereCollider>", "SphereCollider") => true,
                    ("PPtr<Rigidbody>", "Rigidbody") => true,
                    ("PPtr<Light>", "Light") => true,
                    ("PPtr<ParticleSystem>", "ParticleSystem") => true,
                    ("PPtr<$Renderer>", "ParticleSystemRenderer") => true,
                    ("PPtr<$VRCPhysBoneBase>", "VRCPhysBone") => true,
                    ("PPtr<$VRCPhysBoneColliderBase>", "VRCPhysBoneCollider") => true,
                    _ => false
                };
                if (matches) path = instance.Path;
            }
            else if (plan.Nodes.TryGetValue(id, out var node))
                path = field.TypeName switch
                {
                    // Particle trigger slots use the node key for Transform references
                    // and an instance key for each collider on the same node.
                    "PPtr<$Transform>" or "PPtr<Transform>" or "PPtr<Component>" => node.Transform,
                    "PPtr<$GameObject>" or "PPtr<GameObject>" => node.GameObject,
                    "PPtr<$Renderer>" => node.SkinnedMeshRenderer != 0 ? node.SkinnedMeshRenderer : node.MeshRenderer,
                    "PPtr<$SkinnedMeshRenderer>" or "PPtr<SkinnedMeshRenderer>" => node.SkinnedMeshRenderer,
                    "PPtr<MeshRenderer>" => node.MeshRenderer,
                    _ => 0
                };
            if (path == 0)
                throw new InvalidDataException($"Unresolved {field.TypeName} at {field.Name} ({id}).");
            return path;
        }
    }
}
