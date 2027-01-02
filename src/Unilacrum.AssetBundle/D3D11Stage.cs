// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Unilacrum.AssetBundle
{
    public static partial class PrefabBundleWriter
    {
        // One D3D11 segment. Offsets refer to the uncompressed table. Compiler output
        // is preserved verbatim, separate from the resource descriptions.
        sealed class ShaderProgramTable
        {
            readonly List<byte[]> blocks = new();

            public int Add(Action<BinaryWriter> write, bool share = false)
            {
                using var stream = new MemoryStream();
                using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
                writer.Write(202012090);
                write(writer);
                var data = stream.ToArray();
                if (share)
                {
                    int index = blocks.FindIndex(block => block.AsSpan().SequenceEqual(data));
                    if (index >= 0) return index;
                }
                blocks.Add(data);
                return blocks.Count - 1;
            }

            public byte[] ToArray()
            {
                int offset = checked(4 + 12 * blocks.Count);
                var bytes = new byte[checked(offset + blocks.Sum(block => block.Length))];
                using var stream = new MemoryStream(bytes);
                using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
                writer.Write(blocks.Count);
                foreach (var block in blocks)
                {
                    writer.Write(offset); writer.Write(block.Length); writer.Write(0);
                    offset = checked(offset + block.Length);
                }
                foreach (var block in blocks) writer.Write(block);
                return bytes;
            }
        }

        // Keyword variants share only the resource declarations present in
        // every program. Per-variant blocks are deduplicated after encoding.
        sealed class D3D11Stage
        {
            readonly Dictionary<string, int> names;
            readonly ushort[] keywordMask;
            readonly string[] keywords;
            readonly int type;
            readonly D3D11Bindings common;
            readonly List<(ReadOnlyMemory<byte> Program, ushort[] Indices, int[] Attributes, D3D11Bindings Bindings)> variants = new();

            public D3D11Stage(SnapshotField stage, Dictionary<string, int> names, string[] keywords, bool tessellation)
            {
                this.names = names;
                this.keywords = keywords;
                // Tessellation uses the SM5 program types for the entire pass.
                type = stage.Name switch
                {
                    "Vertex" => tessellation ? 16 : VertexProgram, "Fragment" => tessellation ? 18 : FragmentProgram,
                    "Geometry" => tessellation ? 20 : GeometryProgram, "Hull" => 21, "Domain" => 22,
                    _ => throw new InvalidDataException("Unsupported D3D11 stage.")
                };
                int[] Attributes(SnapshotField field)
                {
                    var inputs = field.Children.Select(CapturedInt).ToArray();
                    if (inputs.Any(a => a < 0 || a > 11) || inputs.Distinct().Count() != inputs.Length ||
                        (stage.Name == "Vertex" ? !inputs.Contains(0) : inputs.Length > 0))
                        throw new InvalidDataException("Invalid D3D11 vertex attributes.");
                    return inputs;
                }

                if (stage.TypeName == "FailedD3D11" && stage["variants"].Children.Count == 0 &&
                    stage["attributes"].Children.Count == 0 && stage.Children.Count == 4 &&
                    stage["buffers"].Children.Count == 0 && stage["textures"].Children.Count == 0)
                {
                    // Unity writes two empty hardware tier lists and no parameters.
                    keywordMask = Array.Empty<ushort>();
                    common = new D3D11Bindings(stage["buffers"], stage["textures"]);
                    return;
                }
                var program = stage["program"].GetValue<ReadOnlyMemory<byte>>();
                if (stage.TypeName != "D3D11" || program.IsEmpty)
                    throw new InvalidDataException("Invalid D3D11 program.");
                var attributes = Attributes(stage["attributes"]);
                var inline = stage.Children.SingleOrDefault(f => f.Name == "inlineSamplers");
                var bindings = new D3D11Bindings(stage["buffers"], stage["textures"], inline);
                keywordMask = stage.Children.SingleOrDefault(f => f.Name == "m_SerializedKeywordStateMask")?.Children
                    .Select(f => checked((ushort)f.GetValue<ulong>())).ToArray() ?? Array.Empty<ushort>();
                if (keywordMask.Any(i => i >= keywords.Length) || keywordMask.Distinct().Count() != keywordMask.Length)
                    throw new InvalidDataException("Invalid shader keyword mask.");

                if (stage.Children.SingleOrDefault(f => f.Name == "variants") is { } entries)
                {
                    if (entries.ElementType != "Variant" || entries.Children.Count is < 1 or > 128)
                        throw new InvalidDataException("Invalid shader variant table.");
                    foreach (var entry in entries.Children)
                    {
                        SnapshotField? Override(string name) => entry.Children.SingleOrDefault(f => f.Name == name);
                        var code = Override("program")?.GetValue<ReadOnlyMemory<byte>>() ?? program;
                        var indices = entry["keywords"].Children.Select(f => checked((ushort)CapturedInt(f))).ToArray();
                        if (code.IsEmpty || indices.Any(i => !keywordMask.Contains(i)) ||
                            !indices.SequenceEqual(indices.Distinct().OrderBy(i => i)) ||
                            variants.Any(v => v.Indices.SequenceEqual(indices)))
                            throw new InvalidDataException("Invalid or duplicate shader variant.");
                        var inputs = Override("attributes") is { } overrideInputs ? Attributes(overrideInputs) : attributes;
                        var buffers = Override("buffers");
                        var textures = Override("textures");
                        var samplers = Override("inlineSamplers");
                        var resources = buffers == null && textures == null && samplers == null ? bindings :
                            new D3D11Bindings(buffers ?? stage["buffers"], textures ?? stage["textures"], samplers ?? inline);
                        variants.Add((code, indices, inputs, resources));
                    }
                }
                else variants.Add((program, Array.Empty<ushort>(), attributes, bindings));

                common = new D3D11Bindings(variants.Select(v => v.Bindings).Distinct().ToArray());
                common.Register(names);
            }

            void Code(BinaryWriter w, ReadOnlyMemory<byte> program, ushort[] indices, int[] attributes)
            {
                w.Write(type);
                var info = D3D11ProgramInfo.Measure(program.Span, attributes);
                w.Write(info.Arithmetic); w.Write(info.Textures); w.Write(info.Flow); w.Write(info.Temps);
                w.Write(indices.Length);
                foreach (string keyword in indices.Select(i => keywords[i]).OrderBy(k => k, StringComparer.Ordinal))
                    Text(w, keyword);
                w.Write(program.Length); w.Write(program.Span); Align(w, 4);
                int mask = 0;
                foreach (int attr in attributes) mask |= 1 << attr;
                w.Write(mask);
                w.Write(attributes.Length);
                foreach (int attr in info.Attributes)
                {
                    w.Write(attr);
                    w.Write(attr >= 4 ? attr + 1 : attr); // TEXCOORD0 starts at binding 5
                }
            }

            public void Write(BinaryWriter w, ShaderProgramTable table, long requirements)
            {
                var parameters = variants.Select(v =>
                    table.Add(b => v.Bindings.WriteVariant(b, common), share: true)).ToArray();
                w.Write(0); // No editor programs
                void Tiers()
                {
                    w.Write(4); w.Write(0L); w.Write(0); w.Write(variants.Count);
                }
                Tiers();
                foreach (var variant in variants)
                {
                    w.Write(table.Add(b => Code(b, variant.Program, variant.Indices, variant.Attributes)));
                    w.Write(variant.Indices.Length);
                    foreach (ushort index in variant.Indices) w.Write(index);
                    Align(w, 4);
                    w.Write(requirements); w.Write(type);
                }
                Tiers();
                foreach (int index in parameters) w.Write(index);
                common.WriteCommon(w, names);
                w.Write(keywordMask.Length);
                foreach (ushort index in keywordMask) w.Write(index);
                Align(w, 4);
            }
        }
    }
}
