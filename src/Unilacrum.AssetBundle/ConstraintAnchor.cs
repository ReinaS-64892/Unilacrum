// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static Unilacrum.AssetBundle.PrefabBundleWriter;

namespace Unilacrum.AssetBundle
{
    // These are preload dependencies, not children of the avatar. Instantiating
    // the avatar must not clone the fixed reference frame of a world constraint.
    internal sealed class ConstraintAnchor
    {
        readonly ObjectSnapshot data;
        readonly List<ConstraintAnchor> children = new();
        long parent;
        internal long GameObject { get; }
        internal long Transform => GameObject + 1;

        internal ConstraintAnchor(ObjectSnapshot snapshot, long gameObject)
        {
            data = snapshot;
            GameObject = gameObject;
            if (data.TypeName != "Transform" || data.Fields.Count != 7 ||
                data.Fields.SingleOrDefault(f => f.Name == "m_Father") is not
                    { IsReference: true, TypeName: "PPtr<Transform>" })
                throw new InvalidDataException("Invalid external constraint transform.");
        }

        internal static void Connect(IReadOnlyDictionary<string, ConstraintAnchor> anchors)
        {
            var queue = new Queue<ConstraintAnchor>();
            foreach (var anchor in anchors.Values)
            {
                string key = anchor.data["m_Father"].GetValue<string>();
                if (key.Length == 0) queue.Enqueue(anchor);
                else if (anchors.TryGetValue(key, out var ancestor))
                {
                    anchor.parent = ancestor.Transform;
                    ancestor.children.Add(anchor);
                }
                else throw new InvalidDataException("Missing external constraint parent.");
            }
            int remaining = anchors.Count;
            while (queue.Count > 0)
            {
                remaining--;
                foreach (var child in queue.Dequeue().children) queue.Enqueue(child);
            }
            if (remaining != 0) throw new InvalidDataException("Cyclic external constraint hierarchy.");
        }

        internal void WriteObject(BinaryWriter w)
        {
            long layer = data["m_Layer"].GetValue<long>();
            if (layer is < 0 or > 31) throw new InvalidDataException("Invalid constraint source layer.");
            w.Write(1);
            Reference(w, Transform);
            w.Write((int)layer);
            Text(w, data["m_Name"].GetValue<string>());
            w.Write((ushort)0);
            w.Write(data["m_IsActive"].GetValue<bool>());
        }

        internal void WriteTransform(BinaryWriter w)
        {
            Reference(w, GameObject);
            ComponentLayout.WriteAnchorPose(w, data);
            w.Write(children.Count);
            foreach (var child in children) Reference(w, child.Transform);
            Reference(w, parent);
        }
    }

    internal sealed partial class ComponentLayout
    {
        internal static void WriteAnchorPose(BinaryWriter w, ObjectSnapshot data)
        {
            Rotation("m_LocalRotation").Encode(w, data["m_LocalRotation"]);
            V3("m_LocalPosition").Encode(w, data["m_LocalPosition"]);
            V3("m_LocalScale").Encode(w, data["m_LocalScale"]);
        }
    }
}
