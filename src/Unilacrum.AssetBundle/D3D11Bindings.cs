// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Unilacrum.AssetBundle
{
    public static partial class PrefabBundleWriter
    {
        // Resource declarations from one compiled program. The binding slot of
        // a constant buffer and the parameters active in it can vary independently.
        internal sealed class D3D11Bindings
        {
            public readonly struct Constant : IEquatable<Constant>
            {
                public readonly string Name;
                public readonly int Offset, Count, Type, Rows, Columns;
                public readonly bool Matrix;

                public bool Equals(Constant other) => Name == other.Name && Offset == other.Offset &&
                    Count == other.Count && Type == other.Type && Rows == other.Rows &&
                    Columns == other.Columns && Matrix == other.Matrix;
                public override bool Equals(object? obj) => obj is Constant other && Equals(other);
                public override int GetHashCode() => HashCode.Combine(Name, Offset, Count, Type, Rows, Columns, Matrix);

                public Constant(SnapshotField field, int size)
                {
                    Name = BindingName(field);
                    Offset = CapturedInt(field["offset"]);
                    Count = CapturedInt(field["size"]);
                    Type = CapturedInt(field["type"]);
                    Rows = CapturedInt(field["rows"]);
                    Columns = CapturedInt(field["columns"]);
                    Matrix = field["kind"].GetValue<string>() switch
                    {
                        "Matrix" => true, "Vector" => false,
                        _ => throw new NotSupportedException("Only matrix and vector shader constants are supported.")
                    };
                    if (Offset < 0 || Offset >= size || Offset % 4 != 0 || Count < 0 || Count > size / 16 ||
                        Rows < 1 || Rows > 4 || Columns < 1 || Columns > 4 || Type is not (0 or 1))
                        throw new InvalidDataException("Invalid D3D11 constant.");
                }
            }

            static string BindingName(SnapshotField binding)
            {
                string name = binding["name"].GetValue<string>();
                if (string.IsNullOrEmpty(name)) throw new InvalidDataException("Empty shader binding name.");
                return name;
            }

            public readonly (string Name, int Size, Constant[] Fields)[] Buffers;
            public readonly (string Name, int Slot)[] Slots;
            public readonly (string Name, int Slot, int Sampler, int Dimension, bool Ms)[] Textures;
            public readonly (int State, int Slot)[] Samplers;

            public D3D11Bindings(SnapshotField buffers, SnapshotField textures, SnapshotField? inline = null)
            {
                if (buffers.Children.Count > 14 || textures.Children.Count > 128)
                    throw new InvalidDataException("Too many D3D11 resource bindings.");
                Buffers = buffers.Children.Select(b =>
                {
                    int size = CapturedInt(b["size"]);
                    if (size <= 0 || size > 65536 || size % 16 != 0)
                        throw new InvalidDataException("Invalid D3D11 constant buffer size.");
                    return (BindingName(b), size, b["fields"].Children.Select(f => new Constant(f, size)).ToArray());
                }).ToArray();
                if (Buffers.Select(b => b.Name).Distinct().Count() != Buffers.Length)
                    throw new InvalidDataException("Duplicate D3D11 constant buffer.");
                Slots = Buffers.Select((b, i) => (b.Name, i)).ToArray();

                var samplers = new HashSet<int>();
                Textures = textures.Children.Select(t =>
                {
                    int slot = CapturedInt(t["index"]), sampler = CapturedInt(t["sampler"]);
                    int dimension = CapturedInt(t["dimension"]);
                    if (slot < 0 || slot >= 128 || sampler < -1 || sampler >= 16 || dimension < 2 || dimension > 6)
                        throw new InvalidDataException("Invalid D3D11 texture binding.");
                    if (sampler >= 0) samplers.Add(sampler);
                    return (BindingName(t), slot, sampler, dimension, t["ms"].GetValue<bool>());
                }).ToArray();
                if (Textures.Select(t => t.Slot).Distinct().Count() != Textures.Length)
                    throw new InvalidDataException("Duplicate D3D11 texture slot.");

                if (inline != null)
                {
                    if (inline.ElementType != "Sampler") throw new InvalidDataException("Expected inline samplers.");
                    Samplers = inline.Children.Select(s =>
                    {
                        int slot = CapturedInt(s["slot"]), state = CapturedInt(s["state"]);
                        if ((uint)slot >= 16 || !samplers.Add(slot) || state is not (0 or 1 or 2 or 0x54 or 0x55 or 0x56))
                            throw new InvalidDataException("Invalid inline sampler.");
                        return (state, slot);
                    }).ToArray();
                    return;
                }
                // Older captures don't carry standalone slots. The selected lilToon profile declares standalone trilinear
                // repeat, then linear clamp before its material samplers.
                Samplers = Enumerable.Range(0, samplers.Count == 0 ? 0 : samplers.Max() + 1)
                    .Where(i => !samplers.Contains(i)).Select((slot, i) => (i == 0 ? 2 : 0x55, slot)).ToArray();
                if (Samplers.Length > 2) throw new NotSupportedException("Unrecognized inline samplers.");
            }

            public D3D11Bindings(IReadOnlyList<D3D11Bindings> variants)
            {
                T[] Shared<T>(Func<D3D11Bindings, IEnumerable<T>> select) =>
                    variants.Select(select).Aggregate((left, right) => left.Intersect(right)).ToArray();
                Slots = Shared(v => v.Slots);
                Textures = Shared(v => v.Textures);
                Samplers = Shared(v => v.Samplers);
                // Common declarations use the first program's buffer size.
                // Each parameter block below retains its actual size.
                Buffers = Shared(v => v.Buffers.Select(b => b.Name)).Select(name =>
                {
                    int size = variants[0].Buffers.Single(b => b.Name == name).Size;
                    var fields = Shared(v => v.Buffers.Single(b => b.Name == name).Fields);
                    return (name, size, fields);
                }).Where(b => b.fields.Length > 0).ToArray();
            }

            public void Register(Dictionary<string, int> names)
            {
                void Add(string name)
                {
                    if (!names.ContainsKey(name)) names.Add(name, names.Count);
                }
                foreach (var t in Textures) Add(t.Name);
                foreach (var b in Buffers) Add(b.Name);
                foreach (var b in Buffers)
                    foreach (var c in b.Fields) Add(c.Name);
                foreach (var b in Slots) Add(b.Name);
            }

            public void WriteCommon(BinaryWriter w, Dictionary<string, int> names)
            {
                w.Write(0L); // No loose vectors or matrices
                w.Write(Textures.Length);
                foreach (var t in Textures)
                {
                    w.Write(names[t.Name]); w.Write(t.Slot); w.Write(t.Sampler);
                    w.Write(t.Ms); w.Write((byte)t.Dimension); Align(w, 4);
                }
                w.Write(0); // No structured buffers
                w.Write(Buffers.Length);
                foreach (var buffer in Buffers)
                {
                    w.Write(names[buffer.Name]);
                    void Parameters(bool matrix)
                    {
                        var items = buffer.Fields.Where(f => f.Matrix == matrix).ToArray();
                        w.Write(items.Length);
                        foreach (var field in items)
                        {
                            w.Write(names[field.Name]); w.Write(field.Offset); w.Write(field.Count);
                            w.Write((byte)field.Type); w.Write((byte)(matrix ? field.Rows : field.Columns));
                            Align(w, 4);
                        }
                    }
                    Parameters(true);
                    Parameters(false);
                    w.Write(0); w.Write(buffer.Size); w.Write(1); // No structs, partial constant buffer
                }
                w.Write(Slots.Length);
                foreach (var slot in Slots)
                {
                    w.Write(names[slot.Name]); w.Write(slot.Slot); w.Write(1);
                }
                w.Write(0); // No UAVs
                w.Write(Samplers.Length);
                foreach (var sampler in Samplers) { w.Write(sampler.State); w.Write(sampler.Slot); }
            }

            // Every variant carries its own ordered buffer list, including
            // buffers whose fields have all moved to the common parameters.
            public void WriteVariant(BinaryWriter w, D3D11Bindings common)
            {
                w.Write(Buffers.Length + 1);
                w.Write(0L); w.Write(0L); // No loose parameters
                foreach (var buffer in Buffers)
                {
                    Text(w, buffer.Name);
                    w.Write(buffer.Size);
                    var shared = common.Buffers.SingleOrDefault(b => b.Name == buffer.Name).Fields;
                    var fields = shared == null ? buffer.Fields : buffer.Fields.Except(shared).ToArray();
                    w.Write(fields.Length);
                    foreach (var field in fields)
                    {
                        Text(w, field.Name);
                        w.Write(field.Type); w.Write(field.Rows); w.Write(field.Columns);
                        w.Write(field.Matrix ? 1 : 0); w.Write(field.Count); w.Write(field.Offset);
                    }
                    w.Write(0); // No structs
                }
                var textures = Textures.Except(common.Textures).ToArray();
                var slots = Slots.Except(common.Slots).ToArray();
                var samplers = Samplers.Except(common.Samplers).ToArray();
                w.Write(textures.Length + slots.Length + samplers.Length);
                foreach (var texture in textures)
                {
                    Text(w, texture.Name);
                    w.Write(0); w.Write(texture.Slot); w.Write(texture.Sampler);
                    w.Write((texture.Dimension << 1) | (texture.Ms ? 1 : 0));
                }
                foreach (var slot in slots)
                {
                    Text(w, slot.Name);
                    w.Write(1); w.Write(slot.Slot); w.Write(0);
                }
                foreach (var sampler in samplers)
                {
                    Text(w, "");
                    w.Write(4); w.Write(sampler.Slot); w.Write(sampler.State);
                }
            }
        }
    }
}
