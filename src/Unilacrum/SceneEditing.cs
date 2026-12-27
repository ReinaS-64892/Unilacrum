// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using static Unilacrum.ComponentValue;

namespace Unilacrum
{
    public sealed partial class SceneDocument
    {
        // Only allocate the index when authoring new objects. Imported IDs stay untouched.
        private HashSet<long>? allocated;
        // Unity rejects small sequential IDs on newly authored prefab assets.
        private long nextId = 1L << 40;

        internal void Track(long id) => allocated?.Add(id);
        private void Track(SceneNode node)
        {
            if (allocated == null) return;
            if (node.UnityIds() is { } ids)
            {
                Track(ids.GameObject);
                Track(ids.Transform);
            }
            Track(node.Data.MeshFilterFileId);
            Track(node.Data.MeshRendererFileId);
            Track(node.Data.MeshColliderFileId);
            foreach (var component in node.Components) Track(component.FileId);
        }

        internal long AllocateId()
        {
            if (allocated == null)
            {
                allocated = new HashSet<long>();
                foreach (var node in nodes) Track(node);
                foreach (var setting in settings) Track(setting.FileId);
                foreach (var prefab in prefabs)
                    foreach (var doc in prefab.Documents) Track(doc.FileId);
            }
            while (!allocated.Add(nextId)) nextId++;
            return nextId++;
        }

        public IEnumerable<SceneNode> Roots => nodes.Where(n => n.ParentId == null && n.PrefabParentFileId == 0);

        public SceneNode CreateGameObject(string name, SceneNode? parent = null)
        {
            if (parent != null && parent.Scene != this) throw new ArgumentException("Parent belongs to another scene.");
            return AddNode(FormattableString.Invariant($"unity:{AllocateId()}:{AllocateId()}"), name, parent?.Id);
        }
    }

    public sealed partial class SceneNode
    {
        public SceneDocument Scene { get; }
        public SceneNode? Parent => ParentId == null ? null : Scene.Nodes.Single(n => n.Id == ParentId);
        public IEnumerable<SceneNode> Children => Scene.Nodes.Where(n => n.ParentId == Id);
        public SceneNode CreateChild(string name) => Scene.CreateGameObject(name, this);

        public SceneNode? Find(string path)
        {
            SceneNode? current = this;
            foreach (var name in path.Split('/'))
                current = current?.Children.FirstOrDefault(n => n.Name == name);
            return current;
        }

        // Local TRS stays unchanged. Prefab links require editing their override records.
        public void SetParent(SceneNode? parent)
        {
            if (parent != null && parent.Scene != Scene) throw new ArgumentException("Parent belongs to another scene.");
            if (PrefabParentFileId != 0) throw new InvalidOperationException("Flatten the prefab before reparenting.");
            int remaining = Scene.Nodes.Count;
            for (var p = parent; p != null; p = p.Parent)
                if (p == this || remaining-- == 0) throw new InvalidOperationException("Hierarchy cycle.");
            Data.ParentId = parent?.Id ?? "";
        }

        private (long GameObject, long Transform) StableIds => UnityIds() ??
            throw new InvalidOperationException("Use CreateGameObject for stable local references.");
        public ComponentValue GameObjectReference => Reference(StableIds.GameObject).InScene(Scene);
        public ComponentValue TransformReference => Reference(StableIds.Transform).InScene(Scene);

        public SceneComponent? GetComponent(string typeName) => Components.FirstOrDefault(c => c.TypeName == typeName);

        public SceneComponent AddComponent(int classId, string typeName,
            params (string Key, ComponentValue Value)[] fields) =>
            AddComponent(classId, Scene.AllocateId(), typeName, fields);

        public SceneComponent AddMonoBehaviour(string scriptGuid, params (string Key, ComponentValue Value)[] fields)
            => AddMonoBehaviour(scriptGuid, 11500000, fields);

        public SceneComponent AddMonoBehaviour(string scriptGuid, long scriptFileId, params (string Key, ComponentValue Value)[] fields)
        {
            if (scriptFileId == 0) throw new ArgumentOutOfRangeException(nameof(scriptFileId));
            if (!Guid.TryParseExact(scriptGuid, "N", out var guid) || guid == Guid.Empty)
                throw new ArgumentException("Expected a script asset GUID.", nameof(scriptGuid));
            return AddComponent(114, "MonoBehaviour", new[]
            {
                ("m_Enabled", Text("1")), ("m_Script", Reference(scriptFileId, guid.ToString("N"))),
                ("m_Name", Text("")), ("m_EditorClassIdentifier", Text(""))
            }.Concat(fields).ToArray());
        }

        public SceneComponent AddBoxCollider(Vector3 size, Vector3 center = default, bool isTrigger = false)
        {
            ComponentValue Float(float f) => Text(f.ToString("R", CultureInfo.InvariantCulture));
            ComponentValue Vector(Vector3 v) => Mapping(("x", Float(v.X)), ("y", Float(v.Y)), ("z", Float(v.Z)));
            return AddComponent(65, "BoxCollider", ("m_Enabled", Text("1")),
                ("m_IsTrigger", Text(isTrigger ? "1" : "0")), ("m_Size", Vector(size)), ("m_Center", Vector(center)));
        }
    }
}
