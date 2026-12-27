// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;

namespace Unilacrum
{
    /// <summary>An ordered property tree. Array entries keep their order and may repeat their names.</summary>
    public sealed class SnapshotField
    {
        internal readonly Wire.SnapshotField Data;
        public string Name => Data.Name;
        public string TypeName => Data.TypeName;
        public string ElementType => Data.ElementType;
        public bool IsArray => ElementType.Length != 0;
        public bool IsReference => Data.ValueCase == Wire.SnapshotField.ValueOneofCase.Reference;
        public IReadOnlyList<SnapshotField> Children { get; }
        public object? Value { get; }
        private readonly int depth;

        public SnapshotField this[string name] => Children.Single(f => f.Name == name);

        public T GetValue<T>() => Value is T typed ? typed :
            throw new InvalidDataException($"Unexpected value for '{Name}' ({TypeName}).");

        public static SnapshotField Scalar(string name, string type, object value)
        {
            var field = new Wire.SnapshotField { Name = name, TypeName = type };
            switch (value)
            {
                case int v: field.SignedValue = v; break;
                case long v: field.SignedValue = v; break;
                case uint v: field.UnsignedValue = v; break;
                case ulong v: field.UnsignedValue = v; break;
                case float v: field.SingleValue = v; break;
                case double v: field.DoubleValue = v; break;
                case bool v: field.BoolValue = v; break;
                case string v: field.Text = v; break;
                case byte[] v: field.BinaryValue = Google.Protobuf.ByteString.CopyFrom(v); break;
                default: throw new ArgumentException("Expected a number, boolean, string or byte array.", nameof(value));
            }
            return new SnapshotField(field);
        }

        public static SnapshotField Reference(string name, string type, string key) =>
            new(new Wire.SnapshotField { Name = name, TypeName = type, Reference = key });

        public static SnapshotField Group(string name, string type, IEnumerable<SnapshotField> fields,
            string elementType = "")
        {
            var children = fields.ToArray();
            return new SnapshotField(new Wire.SnapshotField {
                Name = name, TypeName = type, ElementType = elementType,
                Children = { children.Select(f => f.Data) }
            }, children);
        }

        internal SnapshotField(Wire.SnapshotField field, SnapshotField[]? children = null)
        {
            Data = field;
            if (Name.Length == 0 || TypeName.Length == 0)
                throw new InvalidDataException("Missing snapshot field name or type.");
            Value = field.ValueCase switch
            {
                Wire.SnapshotField.ValueOneofCase.SignedValue => field.SignedValue,
                Wire.SnapshotField.ValueOneofCase.UnsignedValue => field.UnsignedValue,
                Wire.SnapshotField.ValueOneofCase.SingleValue => field.SingleValue,
                Wire.SnapshotField.ValueOneofCase.DoubleValue => field.DoubleValue,
                Wire.SnapshotField.ValueOneofCase.BoolValue => field.BoolValue,
                Wire.SnapshotField.ValueOneofCase.Text => field.Text,
                Wire.SnapshotField.ValueOneofCase.Reference => field.Reference,
                Wire.SnapshotField.ValueOneofCase.BinaryValue => field.BinaryValue.Memory,
                _ => null
            };
            if (Value != null && (IsArray || field.Children.Count != 0))
                throw new InvalidDataException("A scalar field cannot have children.");
            Children = field.Children.Count == 0 ? Array.Empty<SnapshotField>() :
                Array.AsReadOnly(children ?? field.Children.Select(c => new SnapshotField(c)).ToArray());
            depth = Children.Count == 0 ? 1 : 1 + Children.Max(c => c.depth);
            if (depth > 64) throw new InvalidDataException("Snapshot is too deeply nested.");
        }
    }

    /// <summary>Supplementary source data. Only an explicit exporter interprets its fields.</summary>
    public sealed class ObjectSnapshot
    {
        internal readonly Wire.ObjectSnapshot Data;
        public string Key => Data.Key;
        public string TypeName => Data.TypeName;
        public string TypeNamespace => Data.TypeNamespace;
        public string AssemblyName => Data.AssemblyName;
        public string MonoScriptAssemblyName => Data.MonoScriptAssemblyName;
        public IReadOnlyList<SnapshotField> Fields { get; }
        public SnapshotField this[string name] => Fields.Single(f => f.Name == name);

        public ObjectSnapshot(string key, string typeName, IEnumerable<SnapshotField> fields,
            string typeNamespace = "", string assemblyName = "")
            : this(key, typeName, fields, typeNamespace, assemblyName, "") { }

        public ObjectSnapshot(string key, string typeName, IEnumerable<SnapshotField> fields,
            string typeNamespace, string assemblyName, string monoScriptAssemblyName)
            : this(new Wire.ObjectSnapshot { Key = key, TypeName = typeName,
                TypeNamespace = typeNamespace, AssemblyName = assemblyName,
                MonoScriptAssemblyName = monoScriptAssemblyName }, fields.ToArray()) { }

        internal ObjectSnapshot(Wire.ObjectSnapshot data, SnapshotField[]? fields = null)
        {
            Data = data;
            if (string.IsNullOrWhiteSpace(Key) || string.IsNullOrWhiteSpace(TypeName))
                throw new InvalidDataException("Missing snapshot key or type.");
            if (MonoScriptAssemblyName.Length != 0 &&
                MonoScriptAssemblyName != AssemblyName && MonoScriptAssemblyName + ".dll" != AssemblyName)
                throw new InvalidDataException("MonoScript assembly does not match the snapshot identity.");
            if (fields != null) data.Fields.Add(fields.Select(f => f.Data));
            Fields = Array.AsReadOnly(fields ?? data.Fields.Select(f => new SnapshotField(f)).ToArray());
        }
    }

    public sealed partial class SceneNode
    {
        private readonly Dictionary<string, ObjectSnapshot> snapshots = new();
        public IReadOnlyDictionary<string, ObjectSnapshot> Snapshots =>
            new ReadOnlyDictionary<string, ObjectSnapshot>(snapshots);

        public void AddSnapshot(ObjectSnapshot snapshot)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            snapshots.Add(snapshot.Key, snapshot);
            Data.Snapshots.Add(snapshot.Data);
        }
    }
}
