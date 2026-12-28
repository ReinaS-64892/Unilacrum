// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Unilacrum.Yaml.Wire;

namespace Unilacrum
{
    // A view over a subtree in the flat protobuf. Edits update the original message,
    // including when it contains unknown fields from a newer writer.
    public sealed class ComponentValue
    {
        private SceneDocument? scope;
        internal ComponentValue InScene(SceneDocument? scene)
        {
            if (scope != null && scene != null && scope != scene)
                throw new ArgumentException("Local reference belongs to another scene.");
            scope ??= scene;
            return this;
        }

        private readonly Document document;
        private readonly int start;
        private readonly int end;
        private Node Data => document.Nodes[start];
        public Node.KindOneofCase Kind => Data.KindCase;
        public string Tag => Data.Tag;
        public string Scalar
        {
            get => Kind == Node.KindOneofCase.Scalar ? Data.Scalar : throw new InvalidOperationException();
            set
            {
                if (Kind != Node.KindOneofCase.Scalar) throw new InvalidOperationException();
                Data.Scalar = value;
            }
        }

        public static ComponentValue Text(string value) =>
            new(new Document { Nodes = { new Node { Scalar = value } } }, 0);

        // As with SetEntry, reacquire views of the document after changing its size.
        internal void ReplaceWith(ComponentValue replacement)
        {
            replacement.InScene(scope);
            var copy = new Document();
            replacement.CopyTo(copy);
            Splice(start, end, copy);
        }

        // Wire nodes form a flat preorder list. Move the tail once instead
        // of shifting it on every insertion/removal in a large array.
        void Splice(int first, int after, Document copy)
        {
            if (ends != null) ends[0] = 0; // Invalidate all views, even for same-size replacements.
            var nodes = document.Nodes;
            int count = nodes.Count;
            int delta = copy.Nodes.Count - (after - first);
            if (delta > 0)
            {
                for (int i = 0; i < delta; i++) nodes.Add(copy.Nodes[i]);
                for (int i = count - 1; i >= after; i--) nodes[i + delta] = nodes[i];
            }
            else if (delta < 0)
            {
                for (int i = after; i < count; i++) nodes[i + delta] = nodes[i];
                while (nodes.Count > count + delta) nodes.RemoveAt(nodes.Count - 1);
            }
            for (int i = 0; i < copy.Nodes.Count; i++) nodes[first + i] = copy.Nodes[i];
        }

        internal void SetEntry(string name, ComponentValue? existing, ComponentValue? replacement)
        {
            var copy = new Document();
            if (existing == null)
            {
                copy.Nodes.Add(new Node { Scalar = name });
                Data.Mapping++;
            }
            if (replacement == null)
            {
                if (existing == null) throw new ArgumentException("Missing entry.");
                Splice(existing.start - 1, existing.end, copy);
                Data.Mapping--;
                return;
            }
            replacement.CopyTo(copy);
            Splice(existing?.start ?? end, existing?.end ?? end, copy);
        }

        internal void CopyTo(Document target)
        {
            for (int i = start; i < end; i++) target.Nodes.Add(document.Nodes[i].Clone());
        }

        public static ComponentValue Sequence(params ComponentValue[] items)
        {
            var doc = new Document { Nodes = { new Node { Sequence = (uint)items.Length } } };
            foreach (var item in items) item.CopyTo(doc);
            var result = new ComponentValue(doc, 0);
            foreach (var item in items) result.InScene(item.scope);
            return result;
        }

        public static ComponentValue Mapping(params (string Key, ComponentValue Value)[] entries)
        {
            var doc = new Document { Nodes = { new Node { Mapping = (uint)entries.Length } } };
            foreach (var (key, value) in entries)
            {
                doc.Nodes.Add(new Node { Scalar = key });
                value.CopyTo(doc);
            }
            var result = new ComponentValue(doc, 0);
            foreach (var entry in entries) result.InScene(entry.Value.scope);
            return result;
        }

        public static ComponentValue Reference(long fileId, string? guid = null, int type = 3)
        {
            var id = Text(fileId.ToString(CultureInfo.InvariantCulture));
            var result = guid == null ? Mapping(("fileID", id)) :
                Mapping(("fileID", id), ("guid", Text(guid)), ("type", Text(type.ToString(CultureInfo.InvariantCulture))));
            result.Data.Flow = true;
            return result;
        }

        internal Document AsComponent(int classId, long fileId, string typeName)
        {
            var doc = new Document { ClassId = classId, FileId = fileId };
            Mapping((typeName, this)).CopyTo(doc);
            return doc;
        }

        // Mutable view over the complete tree, including non-component Unity documents.
        public static ComponentValue FromDocument(Document document)
        {
            var root = new ComponentValue(document, 0);
            if (!root.IsWholeDocument) throw new InvalidDataException("Trailing document nodes.");
            return root;
        }

        internal ComponentValue(Document doc, int first, int depth = 0)
        {
            document = doc;
            start = first;
            if (doc.Nodes.Count >= 32 && first <= 2) ends = new int[doc.Nodes.Count];
            end = Skip(doc, first, depth, ends);
            if (ends != null) ends[0] = end;
        }

        // Index subtree boundaries, never scalar contents (keys can be edited).
        private readonly int[]? ends;
        private ComponentValue(ComponentValue parent, int first, int after)
        {
            document = parent.document;
            start = first;
            end = after;
            ends = parent.ends;
        }

        private int After(int index) => ends != null && ends[0] != 0
            ? ends[index] : Skip(document, index, 0);

        private ComponentValue Child(int index) => new(this, index, After(index));

        public ComponentValue? FieldOrDefault(string name)
        {
            if (Kind != Node.KindOneofCase.Mapping) throw new InvalidOperationException();
            int found = -1;
            for (int i = start + 1; i < end;)
            {
                var key = document.Nodes[i];
                int next = After(i);
                if (key.KindCase == Node.KindOneofCase.Scalar && key.Scalar == name)
                {
                    if (found >= 0) throw new InvalidOperationException("Duplicate field.");
                    found = next;
                }
                i = After(next);
            }
            return found < 0 ? null : Child(found);
        }

        internal IEnumerable<ComponentValue> NestedContainers()
        {
            for (int i = start + 1; i < end;)
            {
                if (Kind == Node.KindOneofCase.Mapping) i = After(i);
                if (document.Nodes[i].KindCase != Node.KindOneofCase.Scalar) yield return Child(i);
                i = After(i);
            }
        }

        private static int Skip(Document doc, int index, int depth, int[]? offsets = null)
        {
            if (depth > 128 || index >= doc.Nodes.Count)
                throw new InvalidDataException("Truncated or excessively nested component.");
            int first = index;
            var value = doc.Nodes[index++];
            long count = value.KindCase switch
            {
                Node.KindOneofCase.Scalar => 0,
                Node.KindOneofCase.Sequence => value.Sequence,
                Node.KindOneofCase.Mapping => 2L * value.Mapping,
                _ => throw new InvalidDataException("Missing component value.")
            };
            if (count > doc.Nodes.Count - index) throw new InvalidDataException("Missing component children.");
            while (count-- > 0) index = Skip(doc, index, depth + 1, offsets);
            if (offsets != null) offsets[first] = index;
            return index;
        }

        internal bool IsWholeDocument => start == 0 && end == document.Nodes.Count;

        public IEnumerable<ComponentValue> Items
        {
            get
            {
                if (Kind != Node.KindOneofCase.Sequence) throw new InvalidOperationException();
                for (int i = start + 1; i < end;)
                {
                    var item = Child(i);
                    yield return item;
                    i = item.end;
                }
            }
        }

        public IEnumerable<(ComponentValue Key, ComponentValue Value)> Entries
        {
            get
            {
                if (Kind != Node.KindOneofCase.Mapping) throw new InvalidOperationException();
                for (int i = start + 1; i < end;)
                {
                    var key = Child(i);
                    var value = Child(key.end);
                    yield return (key, value);
                    i = value.end;
                }
            }
        }

        public IEnumerable<ComponentValue> Values(string name)
        {
            if (Kind != Node.KindOneofCase.Mapping) throw new InvalidOperationException();
            for (int i = start + 1; i < end;)
            {
                var key = document.Nodes[i];
                int next = After(i);
                if (key.KindCase == Node.KindOneofCase.Scalar && key.Scalar == name) yield return Child(next);
                i = After(next);
            }
        }

        public ComponentValue this[string name] => FieldOrDefault(name) ?? throw new InvalidOperationException("Missing field.");
        public ComponentValue this[int index] => Items.ElementAt(index);
    }

    public sealed class SceneComponent
    {
        private readonly Document data;
        public long FileId => data.FileId;
        private readonly SceneDocument? scene;
        public ComponentValue Reference => ComponentValue.Reference(FileId).InScene(scene);
        public int ClassId => data.ClassId;
        public string TypeName { get; }
        public ComponentValue Properties { get; private set; }

        internal void SetField(string name, ComponentValue? value)
        {
            if (name is "m_GameObject" or "m_Script") throw new ArgumentException("Reserved field.");
            value?.InScene(scene);
            var existing = Properties.FieldOrDefault(name);
            if (existing == null && value == null) return;
            if (existing?.Kind == Node.KindOneofCase.Scalar && value?.Kind == Node.KindOneofCase.Scalar)
            {
                existing.Scalar = value.Scalar;
                return;
            }
            Properties.SetEntry(name, existing, value);
            // The component header and the property mapping start never move.
            Properties = new ComponentValue(data, 2, 1);
        }

        internal bool TrySetArrayItem(string name, int index, Func<ComponentValue, ComponentValue> edit)
        {
            if (name is "m_GameObject" or "m_Script") throw new ArgumentException("Reserved field.");
            var field = Properties.FieldOrDefault(name);
            if (field?.Kind != Node.KindOneofCase.Sequence || index < 0) return false;
            var item = field.Items.ElementAtOrDefault(index);
            if (item == null) return false;
            item.ReplaceWith(edit(item).InScene(scene));
            Properties = new ComponentValue(data, 2, 1);
            return true;
        }
        public ComponentValue? ScriptReference =>
            ClassId == 114 ? Properties.Values("m_Script").FirstOrDefault() : null;
        public Document ToDocument() => data.Clone();

        internal ComponentValue Owner()
        {
            var owners = Properties.Values("m_GameObject").Take(2).ToList();
            if (owners.Count != 1 || owners[0].Kind != Node.KindOneofCase.Mapping)
                throw new InvalidDataException("Missing or ambiguous component owner.");
            var ids = owners[0].Values("fileID").Take(2).ToList();
            var guids = owners[0].Values("guid").Take(2).ToList();
            if (ids.Count != 1 || ids[0].Kind != Node.KindOneofCase.Scalar || guids.Count > 1 ||
                (guids.Count == 1 && (guids[0].Kind != Node.KindOneofCase.Scalar ||
                                    guids[0].Scalar != "00000000000000000000000000000000")))
                throw new InvalidDataException("Expected a local component owner.");
            return ids[0];
        }

        internal SceneComponent(Document doc, SceneDocument? scene = null)
        {
            this.scene = scene;
            if (!doc.HasFileId || doc.FileId == 0 || !doc.HasClassId || doc.ClassId < 0 ||
                doc.ClassId is 1 or 4 or 1001 or 1660057539 or 29 or 104 or 157 or 196 || doc.Stripped)
                throw new InvalidDataException("Expected an attached component header.");
            data = doc;
            var root = new ComponentValue(doc, 0);
            if (!root.IsWholeDocument || doc.Nodes[0].Mapping != 1)
                throw new InvalidDataException("Expected one component type.");
            var (key, body) = root.Entries.Single();
            if (key.Kind != Node.KindOneofCase.Scalar || string.IsNullOrEmpty(key.Scalar) ||
                body.Kind != Node.KindOneofCase.Mapping)
                throw new InvalidDataException("Expected a component name and property mapping.");
            TypeName = key.Scalar;
            Properties = body;
        }
    }

    public sealed partial class SceneNode
    {
        private readonly List<SceneComponent> components = new();
        public IReadOnlyList<SceneComponent> Components { get; }
        public IReadOnlyList<long> SourceComponentOrder => Data.ComponentOrder.ToList().AsReadOnly();

        public SceneComponent AddComponent(int classId, long fileId, string typeName,
            params (string Key, ComponentValue Value)[] fields)
        {
            var owner = ComponentValue.Reference(UnityIds()?.GameObject ?? 0);
            var body = ComponentValue.Mapping(fields.Prepend(("m_GameObject", owner)).ToArray());
            return Attach(body.InScene(Scene).AsComponent(classId, fileId, typeName));
        }

        public SceneComponent AddComponent(Document document) => Attach(document.Clone());

        internal SceneComponent Attach(Document document)
        {
            var component = new SceneComponent(document, Scene);
            Data.Components.Add(document);
            Scene.Track(component.FileId);
            components.Add(component);
            return component;
        }

        internal (long GameObject, long Transform)? UnityIds()
        {
            var parts = Id.Split(':');
            return parts.Length == 3 && parts[0] == "unity" &&
                long.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var go) &&
                long.TryParse(parts[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var tr)
                ? (go, tr) : null;
        }
    }

    public sealed partial class SceneDocument
    {
        private void ValidateComponents()
        {
            // Older scenes allowed arbitrary node IDs, even names that look like
            // conflicting Unity IDs. Only serialized links require stable identities.
            if (settings.Count == 0 && prefabs.Count == 0 && !nodes.Any(n => n.Components.Count != 0 || n.Data.ComponentOrder.Count != 0 ||
                n.Data.MeshFilterFileId != 0 || n.Data.MeshRendererFileId != 0 || n.Data.MeshColliderFileId != 0)) return;
            var used = new HashSet<long> { 0 };
            void Reserve(long id)
            {
                if (!used.Add(id)) throw new InvalidDataException("Duplicate or zero local identity.");
            }
            var kinds = new HashSet<SceneSettingKind>();
            foreach (var setting in settings)
            {
                Reserve(setting.FileId);
                if (!kinds.Add(setting.Kind)) throw new InvalidDataException("Duplicate scene setting.");
                if (Manifest.Minor < 5) Manifest.Minor = 5;
            }
            foreach (var prefab in prefabs)
                foreach (var doc in prefab.Documents) Reserve(doc.FileId);
            foreach (var node in nodes)
            {
                var ids = node.UnityIds();
                if (ids.HasValue)
                {
                    Reserve(ids.Value.GameObject);
                    Reserve(ids.Value.Transform);
                }
                var data = node.Data;
                if (data.Components.Count == 0 && data.ComponentOrder.Count == 0 &&
                    data.MeshFilterFileId == 0 && data.MeshRendererFileId == 0 && data.MeshColliderFileId == 0) continue;
                if (Manifest.Minor < 2) Manifest.Minor = 2;
                var local = new HashSet<long>();
                if (ids.HasValue) local.Add(ids.Value.Transform);
                if (data.MeshFilterFileId != 0 || data.MeshRendererFileId != 0)
                {
                    Reserve(data.MeshFilterFileId);
                    Reserve(data.MeshRendererFileId);
                    local.Add(data.MeshFilterFileId);
                    local.Add(data.MeshRendererFileId);
                }
                if (data.MeshColliderFileId != 0)
                {
                    if (Manifest.Minor < 21) Manifest.Minor = 21;
                    Reserve(data.MeshColliderFileId);
                    local.Add(data.MeshColliderFileId);
                }
                foreach (var component in node.Components)
                {
                    if (!long.TryParse(component.Owner().Scalar, NumberStyles.Integer, CultureInfo.InvariantCulture,
                            out long owner) || owner != (ids?.GameObject ?? 0))
                        throw new InvalidDataException("Component points to a different GameObject.");
                    if (node.MeshId.Length > 0 && component.ClassId is 23 or 33)
                        throw new InvalidDataException("Duplicate typed and generic rendering components.");
                    Reserve(component.FileId);
                    local.Add(component.FileId);
                }
                node.LinkedRendering?.Validate();
                foreach (long id in data.ComponentOrder)
                    if (!local.Remove(id)) throw new InvalidDataException("Invalid component order.");
            }
        }
    }
}
