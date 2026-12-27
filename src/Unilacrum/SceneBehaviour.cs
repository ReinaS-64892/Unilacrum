// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unilacrum.Behaviours;
using Kind = Unilacrum.Yaml.Wire.Node.KindOneofCase;

namespace Unilacrum
{
    public sealed partial class SceneDocument
    {
        private readonly Dictionary<(string, long), BehaviourSchema> scripts = new();
        public IEnumerable<BehaviourSchema> BehaviourSchemas => Data.Behaviours.Select(s => s.Clone());

        private void IndexSchema(BehaviourSchema schema)
        {
            static bool Valid(BehaviourType type) => type != null && !string.IsNullOrWhiteSpace(type.Name) &&
                !string.IsNullOrWhiteSpace(type.Assembly) && type.Fields.All(f => f.Name.Length != 0);
            if (schema.Guid.Length != 32 || !schema.Guid.All(Uri.IsHexDigit) || schema.Guid.All(c => c == '0') ||
                schema.FileId == 0 || !Valid(schema.Component) || !schema.DataTypes.All(Valid) ||
                schema.DataTypes.GroupBy(t => (t.Assembly, t.Name)).Any(g => g.Count() > 1))
                throw new InvalidDataException("Invalid behaviour schema.");
            if (!scripts.TryAdd((schema.Guid.ToLowerInvariant(), schema.FileId), schema))
                throw new InvalidDataException("Duplicate script identity.");
        }

        public void RegisterBehaviourSchema(BehaviourSchema schema)
        {
            var copy = schema.Clone();
            IndexSchema(copy);
            Data.Behaviours.Add(copy);
        }

        // Resolve from the live m_Script pair, including after a generic edit.
        public IEnumerable<SceneBehaviour> MonoBehaviours
        {
            get
            {
                var components = Nodes.SelectMany(n => n.Components)
                    .Concat(PrefabInstances.SelectMany(p => p.ComponentDocuments));
                foreach (var component in components)
                {
                    if (component.ClassId != 114 || component.TypeName != "MonoBehaviour") continue;
                    var script = SceneBehaviour.ScriptOf(component);
                    BehaviourSchema? schema = null;
                    if (script?.Guid is string guid)
                        scripts.TryGetValue((guid.ToLowerInvariant(), script.FileId), out schema);
                    yield return new SceneBehaviour(component, script, schema);
                }
            }
        }
    }

    public sealed class SceneBehaviour
    {
        private readonly BehaviourSchema? schema;
        public SceneComponent Component { get; }
        public ResourceReference? Script { get; }
        public string? Assembly => schema?.Component.Assembly;
        public string? TypeName => schema?.Component.Name;
        public bool Resolved => schema != null;
        public IEnumerable<BehaviourField> Fields => Bind(Component.Properties, schema?.Component, true);
        public BehaviourField this[string name] => Fields.Single(f => f.Name == name);

        internal SceneBehaviour(SceneComponent component, ResourceReference? script, BehaviourSchema? schema)
        {
            Component = component;
            Script = script;
            this.schema = schema;
        }

        internal static ResourceReference? ScriptOf(SceneComponent component)
        {
            var values = component.Properties.Values("m_Script").Take(2).ToArray();
            if (values.Length != 1) return null;
            try { return new ResourceReference(values[0]); }
            catch (InvalidDataException) { return null; }
        }

        internal BehaviourType? DataType(BehaviourMember member) => schema?.DataTypes.FirstOrDefault(t =>
            t.Assembly == member.TypeAssembly && t.Name == member.Type);

        private static bool Header(string key) => key is "m_ObjectHideFlags" or "m_CorrespondingSourceObject"
            or "m_PrefabInstance" or "m_PrefabAsset" or "m_PrefabParentObject" or "m_PrefabInternal"
            or "m_GameObject" or "m_Enabled" or "m_EditorHideFlags" or "m_Script" or "m_Name"
            or "m_EditorClassIdentifier" or "references";

        internal IEnumerable<BehaviourField> Bind(ComponentValue mapping, BehaviourType? type, bool root)
        {
            var definitions = type?.Fields.ToArray() ?? Array.Empty<BehaviourMember>();
            var current = definitions.ToLookup(f => f.Name);
            var former = definitions.SelectMany(f => f.FormerNames.Distinct().Select(n => (n, f)))
                .ToLookup(pair => pair.n, pair => pair.f);
            var seen = new HashSet<string>();
            var fields = new List<BehaviourField>();
            foreach (var (key, raw) in mapping.Entries)
            {
                var name = key.Kind == Kind.Scalar ? key.Scalar : "";
                var candidates = (current.Contains(name) ? current[name] : former[name]).ToArray();
                if (candidates.Length == 0 && root && Header(name)) continue;
                foreach (var candidate in candidates) seen.Add(candidate.Name);
                fields.Add(new BehaviourField(this, name, candidates.Length == 1 ? candidates[0] : null,
                    raw, candidates.Length > 1));
            }
            // A current key plus its old spelling, duplicate keys and conflicting aliases
            // must never silently select an arbitrary value.
            foreach (var group in fields.Where(f => f.Definition != null).GroupBy(f => f.Name))
                if (group.Count() > 1)
                    foreach (var field in group) field.Ambiguous = true;
            foreach (var field in fields) yield return field;
            foreach (var member in definitions)
                if (!seen.Contains(member.Name))
                    yield return new BehaviourField(this, null, member, null, current[member.Name].Count() > 1);
        }
    }

    public enum BehaviourFieldStatus { Matched, FormerName, UnknownField, Missing, Ambiguous, UnknownType, TypeMismatch, Packed }

    public sealed class BehaviourField
    {
        internal BehaviourMember? Definition { get; }
        internal bool Ambiguous { get; set; }
        public string? SerializedName { get; }
        public string Name => Definition?.Name ?? SerializedName!;
        public BehaviourMember? Member => Definition?.Clone();
        public ComponentValue? Raw { get; }
        public BehaviourValue? Value => Ambiguous ? null : value;
        private readonly BehaviourValue? value;
        public BehaviourFieldStatus Status
        {
            get
            {
                if (Ambiguous) return BehaviourFieldStatus.Ambiguous;
                if (Definition == null) return BehaviourFieldStatus.UnknownField;
                if (Raw == null) return BehaviourFieldStatus.Missing;
                var status = value!.Status;
                return status == BehaviourFieldStatus.Matched && Name != SerializedName
                    ? BehaviourFieldStatus.FormerName : status;
            }
        }

        internal BehaviourField(SceneBehaviour owner, string? name, BehaviourMember? member, ComponentValue? raw, bool ambiguous)
        {
            SerializedName = name;
            Raw = raw;
            Definition = member;
            Ambiguous = ambiguous;
            if (member != null && raw != null) value = new BehaviourValue(owner, member, raw, member.Shape);
        }
    }
}
