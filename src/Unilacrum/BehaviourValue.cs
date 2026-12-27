// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Unilacrum.Behaviours;
using Kind = Unilacrum.Yaml.Wire.Node.KindOneofCase;

namespace Unilacrum
{
    // A typed view of the original tree. No script loading, reflection or second value store.
    public sealed class BehaviourValue
    {
        private readonly SceneBehaviour owner;
        private readonly BehaviourMember member;
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        public ComponentValue Raw { get; }
        public BehaviourKind ValueKind => member.Kind;
        public BehaviourShape Shape { get; }
        public string Type => member.Type;

        internal BehaviourValue(SceneBehaviour owner, BehaviourMember member, ComponentValue raw, BehaviourShape shape)
        {
            this.owner = owner;
            this.member = member;
            Raw = raw;
            Shape = shape;
        }

        public IEnumerable<BehaviourValue> Items => Shape is BehaviourShape.Array or BehaviourShape.List
            ? Raw.Items.Select(item => new BehaviourValue(owner, member, item, BehaviourShape.Value))
            : throw new InvalidOperationException("Expected a collection.");

        public IEnumerable<BehaviourField> Fields => Shape == BehaviourShape.Value &&
            ValueKind is BehaviourKind.Struct or BehaviourKind.Class
            ? owner.Bind(Raw, owner.DataType(member), false)
            : throw new InvalidOperationException("Expected an inline value.");

        public ResourceReference? ObjectReference
        {
            get
            {
                if (ValueKind != BehaviourKind.ObjectReference || Shape != BehaviourShape.Value) return null;
                try { return new ResourceReference(Raw); }
                catch (InvalidDataException) { return null; }
            }
        }

        private static ComponentValue? Single(ComponentValue node, string key)
        {
            if (node.Kind != Kind.Mapping) return null;
            var values = node.Values(key).Take(2).ToArray();
            return values.Length == 1 ? values[0] : null;
        }

        private static long? Rid(ComponentValue value) =>
            Single(value, "rid") is { Kind: Kind.Scalar } id &&
            long.TryParse(id.Scalar, NumberStyles.Integer, Invariant, out long rid) ? rid : null;

        public long? ManagedReferenceId => Shape == BehaviourShape.Value && ValueKind == BehaviourKind.ManagedReference
            ? Rid(Raw) : null;

        // Return the registry entry itself (type and data). Never recursively expand shared/cyclic objects.
        public ComponentValue? ManagedEntry
        {
            get
            {
                if (ManagedReferenceId is not long rid || Single(owner.Component.Properties, "references") is not { } registry ||
                    Single(registry, "RefIds") is not { Kind: Kind.Sequence } entries) return null;
                var matches = entries.Items.Where(item => Rid(item) == rid).Take(2).ToArray();
                return matches.Length == 1 ? matches[0] : null;
            }
        }

        private string? Channels => Type switch
        {
            "UnityEngine.Vector2" => "xy",
            "UnityEngine.Vector3" => "xyz",
            "UnityEngine.Quaternion" or "UnityEngine.Vector4" => "xyzw",
            "UnityEngine.Color" => "rgba",
            _ => null
        };

        // UnityEngine is not a runtime dependency. Color uses Vector4 in RGBA order.
        public object? NumericValue
        {
            get
            {
                if (Shape != BehaviourShape.Value || ValueKind != BehaviourKind.EngineValue ||
                    Channels is not string keys) return null;
                Span<float> values = stackalloc float[4];
                for (int i = 0; i < keys.Length; i++)
                    if (Single(Raw, keys[i].ToString()) is not { Kind: Kind.Scalar } channel ||
                        !float.TryParse(channel.Scalar, NumberStyles.Float, Invariant, out values[i]))
                        return null;
                return keys.Length switch
                {
                    2 => new Vector2(values[0], values[1]),
                    3 => new Vector3(values[0], values[1], values[2]),
                    _ when Type == "UnityEngine.Quaternion" => new Quaternion(values[0], values[1], values[2], values[3]),
                    _ => new Vector4(values[0], values[1], values[2], values[3])
                };
            }
            set
            {
                if (NumericValue is not object original || value == null || value.GetType() != original.GetType())
                    throw new ArgumentException("Expected a matching vector or quaternion.", nameof(value));
                float[] values = value switch
                {
                    Vector2 v => new[] { v.X, v.Y },
                    Vector3 v => new[] { v.X, v.Y, v.Z },
                    Quaternion q => new[] { q.X, q.Y, q.Z, q.W },
                    Vector4 v => new[] { v.X, v.Y, v.Z, v.W },
                    _ => throw new InvalidOperationException()
                };
                string keys = Channels!;
                for (int i = 0; i < keys.Length; i++)
                    Raw[keys[i].ToString()].Scalar = values[i].ToString("R", Invariant);
            }
        }

        public string? EnumName => ValueKind == BehaviourKind.Enum && Scalar is long number
            ? owner.DataType(member)?.EnumValues.FirstOrDefault(p => p.Value == number.ToString(Invariant)).Key : null;

        private object? Parse(string text)
        {
            if (ValueKind == BehaviourKind.Enum)
                return long.TryParse(text, NumberStyles.Integer, Invariant, out var code) && code >= int.MinValue && code <= uint.MaxValue
                    ? code : null;
            if (ValueKind != BehaviourKind.Primitive) return null;
            const NumberStyles integer = NumberStyles.Integer;
            return Type switch
            {
                "string" or "string?" => text,
                "bool" when text is "0" or "1" => text == "1",
                "bool" when bool.TryParse(text, out var b) => b,
                "byte" when byte.TryParse(text, integer, Invariant, out var n) => n,
                "sbyte" when sbyte.TryParse(text, integer, Invariant, out var n) => n,
                "short" when short.TryParse(text, integer, Invariant, out var n) => n,
                "ushort" when ushort.TryParse(text, integer, Invariant, out var n) => n,
                "char" when ushort.TryParse(text, integer, Invariant, out var n) => (char)n,
                "int" when int.TryParse(text, integer, Invariant, out var n) => n,
                "uint" when uint.TryParse(text, integer, Invariant, out var n) => n,
                "long" when long.TryParse(text, integer, Invariant, out var n) => n,
                "ulong" when ulong.TryParse(text, integer, Invariant, out var n) => n,
                "float" when float.TryParse(text, NumberStyles.Float, Invariant, out var n) => n,
                "double" when double.TryParse(text, NumberStyles.Float, Invariant, out var n) => n,
                _ => null
            };
        }

        public object? Scalar
        {
            get => Shape == BehaviourShape.Value && Raw.Kind == Kind.Scalar ? Parse(Raw.Scalar) : null;
            set
            {
                if (Shape != BehaviourShape.Value || Raw.Kind != Kind.Scalar || value == null)
                    throw new InvalidOperationException("Expected a scalar.");
                var text = value switch
                {
                    bool b => b ? "1" : "0",
                    char c => ((ushort)c).ToString(Invariant),
                    float f => f.ToString("R", Invariant),
                    double d => d.ToString("R", Invariant),
                    _ => Convert.ToString(value, Invariant)!
                };
                if (!value.Equals(Parse(text))) throw new ArgumentException("Wrong scalar type.", nameof(value));
                Raw.Scalar = text;
            }
        }

        // Unity text serialization can represent integer collections as one hex
        // scalar. Preserve the original spelling until the caller replaces the array.
        public Array? PackedValues
        {
            get
            {
                if (Shape is not (BehaviourShape.Array or BehaviourShape.List) || Raw.Kind != Kind.Scalar ||
                    ValueKind != BehaviourKind.Primitive || Type is not ("byte" or "int")) return null;
                int width = Type == "byte" ? 2 : 8;
                string text = Raw.Scalar;
                if (text.Length % width != 0) return null;
                byte[] bytes = new byte[text.Length / 2];
                for (int i = 0; i < bytes.Length; i++)
                    if (!byte.TryParse(text.AsSpan(2 * i, 2), NumberStyles.AllowHexSpecifier, Invariant, out bytes[i]))
                        return null;
                if (width == 2) return bytes;
                int[] values = new int[bytes.Length / 4];
                for (int i = 0; i < values.Length; i++)
                    values[i] = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4 * i));
                return values;
            }
            set
            {
                if (Shape is not (BehaviourShape.Array or BehaviourShape.List) || Raw.Kind != Kind.Scalar ||
                    ValueKind != BehaviourKind.Primitive) throw new InvalidOperationException("Expected a packed collection.");
                byte[] bytes;
                if (Type == "byte" && value is byte[] octets) bytes = octets;
                else if (Type == "int" && value is int[] values)
                {
                    bytes = new byte[checked(values.Length * 4)];
                    for (int i = 0; i < values.Length; i++)
                        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4 * i), values[i]);
                }
                else throw new ArgumentException("Expected a matching integer array.", nameof(value));
                const string digits = "0123456789abcdef";
                Raw.Scalar = string.Create(checked(bytes.Length * 2), bytes, (chars, data) =>
                {
                    for (int i = 0; i < data.Length; i++)
                    {
                        chars[2 * i] = digits[data[i] >> 4];
                        chars[2 * i + 1] = digits[data[i] & 15];
                    }
                });
            }
        }

        public BehaviourFieldStatus Status
        {
            get
            {
                if (ValueKind == BehaviourKind.Unknown) return BehaviourFieldStatus.UnknownType;
                if (Shape is BehaviourShape.Array or BehaviourShape.List)
                {
                    if (Raw.Kind == Kind.Scalar && ValueKind == BehaviourKind.Primitive && Type is "int" or "byte")
                        return PackedValues == null ? BehaviourFieldStatus.TypeMismatch : BehaviourFieldStatus.Matched;
                    if (Raw.Kind == Kind.Scalar && ValueKind is BehaviourKind.Primitive or BehaviourKind.Enum &&
                        Type is not ("string" or "string?") && Raw.Scalar.Length % 2 == 0 && Raw.Scalar.All(Uri.IsHexDigit))
                        return BehaviourFieldStatus.Packed;
                    if (Raw.Kind != Kind.Sequence) return BehaviourFieldStatus.TypeMismatch;
                    foreach (var item in Items)
                    {
                        var status = item.Status;
                        if (status != BehaviourFieldStatus.Matched) return status;
                    }
                    return BehaviourFieldStatus.Matched;
                }
                if (Shape != BehaviourShape.Value) return BehaviourFieldStatus.UnknownType;
                bool? valid = ValueKind switch
                {
                    BehaviourKind.Primitive or BehaviourKind.Enum => Scalar != null,
                    BehaviourKind.Struct or BehaviourKind.Class => Raw.Kind == Kind.Mapping,
                    BehaviourKind.ObjectReference => ObjectReference != null,
                    BehaviourKind.ManagedReference => ManagedReferenceId.HasValue,
                    BehaviourKind.EngineValue when Channels != null => NumericValue != null,
                    BehaviourKind.EngineValue => Raw.Kind == Kind.Mapping || (Type == "UnityEngine.Hash128" && Raw.Kind == Kind.Scalar),
                    _ => null
                };
                return valid == null ? BehaviourFieldStatus.UnknownType :
                    valid.Value ? BehaviourFieldStatus.Matched : BehaviourFieldStatus.TypeMismatch;
            }
        }
    }
}
