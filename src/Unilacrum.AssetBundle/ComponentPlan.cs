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
        internal IEnumerable<Instance> All => instances.Values;
        internal readonly ILookup<long, Instance> ByOwner;
        internal readonly ComponentLayout[] Scripts;

        internal ComponentPlan(IEnumerable<SceneNode> nodes, PrefabPlan plan, bool avatar, ref long next)
        {
            foreach (var node in nodes)
                foreach (var snapshot in node.Snapshots.Values)
                {
                    if (!snapshot.Key.StartsWith("AvatarComponent.", StringComparison.Ordinal)) continue;
                    if (!avatar) throw new NotSupportedException("Avatar components require an avatar profile.");
                    var instance = new Instance(snapshot, plan.Nodes[node.Id].GameObject, next++);
                    if (plan.Nodes.ContainsKey(snapshot.Key) || !instances.TryAdd(snapshot.Key, instance))
                        throw new InvalidDataException($"Ambiguous component key {snapshot.Key}.");
                }
            ByOwner = All.ToLookup(i => i.Owner);
            Scripts = All.Select(i => i.Layout).Where(l => l.Managed).Distinct().ToArray();
        }

        // The capture uses node IDs for unique node properties, and a separate
        // instance key for components which can occur more than once per owner.
        internal long Resolve(PrefabPlan plan, SnapshotField field)
        {
            string id = field.GetValue<string>();
            if (id.Length == 0) return 0;
            long path = 0;
            if (instances.TryGetValue(id, out var instance))
            {
                bool matches = (field.TypeName, instance.Snapshot.TypeName) switch
                {
                    ("PPtr<$VRCPhysBoneBase>", "VRCPhysBone") => true,
                    ("PPtr<$VRCPhysBoneColliderBase>", "VRCPhysBoneCollider") => true,
                    _ => false
                };
                if (matches) path = instance.Path;
            }
            else if (plan.Nodes.TryGetValue(id, out var node))
                path = field.TypeName switch
                {
                    "PPtr<$Transform>" or "PPtr<Transform>" => node.Transform,
                    "PPtr<$GameObject>" or "PPtr<GameObject>" => node.GameObject,
                    "PPtr<$Renderer>" => node.SkinnedMeshRenderer != 0 ? node.SkinnedMeshRenderer : node.MeshRenderer,
                    "PPtr<SkinnedMeshRenderer>" => node.SkinnedMeshRenderer,
                    "PPtr<MeshRenderer>" => node.MeshRenderer,
                    _ => 0
                };
            if (path == 0)
                throw new InvalidDataException($"Unresolved {field.TypeName} at {field.Name} ({id}).");
            return path;
        }
    }
}
