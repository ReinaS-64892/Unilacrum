using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Unilacrum.AssetBundle
{
    public static partial class PrefabBundleWriter
    {
        // One D3D11 segment. Offsets refer to the uncompressed table. Programs
        // are opaque compiler output, separate from the resource descriptions.
        sealed class ShaderProgramTable
        {
            readonly List<byte[]> blocks = new();

            public int Add(Action<BinaryWriter> write)
            {
                using var stream = new MemoryStream();
                using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
                writer.Write(202012090);
                write(writer);
                blocks.Add(stream.ToArray());
                return blocks.Count - 1;
            }

            public byte[] ToArray()
            {
                using var stream = new MemoryStream();
                using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
                writer.Write(blocks.Count);
                int offset = checked(4 + 12 * blocks.Count);
                foreach (var block in blocks)
                {
                    writer.Write(offset); writer.Write(block.Length); writer.Write(0);
                    offset = checked(offset + block.Length);
                }
                foreach (var block in blocks) writer.Write(block);
                return stream.ToArray();
            }
        }

        // A Win64 shader model 3.5 pass, compiled for one set of keywords.
        sealed class D3D11Stage
        {
            readonly Dictionary<string, int> names;
            readonly IReadOnlyList<SnapshotField> buffers, textures;
            readonly ReadOnlyMemory<byte> program;
            readonly int[] attributes;
            readonly int type;

            public D3D11Stage(SnapshotField stage, Dictionary<string, int> names)
            {
                this.names = names;
                type = stage.Name switch
                {
                    "Vertex" => VertexProgram, "Fragment" => FragmentProgram, "Geometry" => GeometryProgram,
                    _ => throw new InvalidDataException("Unsupported D3D11 stage.")
                };
                program = stage["program"].GetValue<ReadOnlyMemory<byte>>();
                attributes = stage["attributes"].Children.Select(ShaderInt).ToArray();
                buffers = stage["buffers"].Children;
                textures = stage["textures"].Children;
                if (stage.TypeName != "D3D11" || program.IsEmpty || buffers.Count > 14 || textures.Count > 128 ||
                    attributes.Any(a => a < 0 || a > 11) || attributes.Distinct().Count() != attributes.Length ||
                    (type == VertexProgram ? !attributes.Contains(0) : attributes.Length > 0))
                    throw new InvalidDataException("Invalid D3D11 program or vertex attributes.");

                void Register(SnapshotField binding)
                {
                    string name = binding["name"].GetValue<string>();
                    if (string.IsNullOrEmpty(name)) throw new InvalidDataException("Empty shader binding name.");
                    if (!names.ContainsKey(name)) names.Add(name, names.Count);
                }
                foreach (var texture in textures) Register(texture);
                foreach (var buffer in buffers) Register(buffer);
                foreach (var buffer in buffers)
                    foreach (var field in buffer["fields"].Children) Register(field);
            }

            int Name(SnapshotField binding) => names[binding["name"].GetValue<string>()];

            void Layout(BinaryWriter w)
            {
                w.Write(buffers.Count + 1);
                w.Write(0L); w.Write(0L); // No loose parameters
                foreach (var buffer in buffers)
                {
                    Text(w, buffer["name"].GetValue<string>());
                    w.Write(ShaderInt(buffer["size"]));
                    w.Write(0L); // Parameters shared by this stage are stored in the pass
                }
                w.Write(0);
            }

            void Code(BinaryWriter w)
            {
                w.Write(type);
                w.Write(0L); w.Write(0L); // No instruction statistics
                w.Write(0); // No keyword variants
                w.Write(program.Length); w.Write(program.Span); Align(w, 4);
                int mask = 0;
                foreach (int attr in attributes) mask |= 1 << attr;
                w.Write(mask);
                w.Write(attributes.Length);
                foreach (int attr in attributes)
                {
                    w.Write(attr);
                    w.Write(attr >= 4 ? attr + 1 : attr); // TEXCOORD0 starts at binding 5
                }
            }

            public void Write(BinaryWriter w, ShaderProgramTable table, long requirements)
            {
                int parameters = table.Add(Layout);
                int code = table.Add(Code);
                w.Write(0); // No editor programs
                void Tiers()
                {
                    w.Write(4); w.Write(0L); w.Write(0); w.Write(1);
                }
                Tiers();
                w.Write(code); w.Write(0);
                w.Write(requirements); w.Write(type);
                Tiers();
                w.Write(parameters);
                w.Write(0L); // No loose vectors or matrices
                w.Write(textures.Count);
                var samplers = new HashSet<int>();
                foreach (var binding in textures)
                {
                    int slot = ShaderInt(binding["index"]), sampler = ShaderInt(binding["sampler"]);
                    int dimension = ShaderInt(binding["dimension"]);
                    if (slot < 0 || slot >= 128 || sampler < -1 || sampler >= 16 || dimension < 2 || dimension > 6)
                        throw new InvalidDataException("Invalid D3D11 texture binding.");
                    if (sampler >= 0) samplers.Add(sampler);
                    w.Write(Name(binding)); w.Write(slot); w.Write(sampler);
                    w.Write(binding["ms"].GetValue<bool>()); w.Write((byte)dimension); Align(w, 4);
                }
                w.Write(0); // No structured buffers
                w.Write(buffers.Count);
                foreach (var buffer in buffers) ConstantBuffer(w, buffer);
                w.Write(buffers.Count);
                for (int index = 0; index < buffers.Count; index++)
                {
                    w.Write(Name(buffers[index])); w.Write(index); w.Write(1);
                }
                w.Write(0); // No UAVs
                // The selected lilToon profile declares standalone trilinear
                // repeat, then linear clamp before its material samplers.
                int[] slots = Enumerable.Range(0, samplers.Count == 0 ? 0 : samplers.Max() + 1)
                    .Where(i => !samplers.Contains(i)).ToArray();
                if (slots.Length > 2) throw new NotSupportedException("Unrecognized inline samplers.");
                w.Write(slots.Length);
                for (int i = 0; i < slots.Length; i++)
                {
                    w.Write(i == 0 ? 2 : 0x55);
                    w.Write(slots[i]);
                }
                w.Write(0); // No keyword mask
            }

            void ConstantBuffer(BinaryWriter w, SnapshotField buffer)
            {
                var fields = buffer["fields"].Children;
                int size = ShaderInt(buffer["size"]);
                if (size <= 0 || size > 65536 || size % 16 != 0)
                    throw new InvalidDataException("Invalid D3D11 constant buffer size.");
                w.Write(Name(buffer));
                void Parameters(string kind)
                {
                    var items = fields.Where(f => f["kind"].GetValue<string>() == kind).ToArray();
                    w.Write(items.Length);
                    foreach (var field in items)
                    {
                        int offset = ShaderInt(field["offset"]), count = ShaderInt(field["size"]);
                        int dataType = ShaderInt(field["type"]);
                        int rows = ShaderInt(field["rows"]), columns = ShaderInt(field["columns"]);
                        if (offset < 0 || offset >= size || offset % 4 != 0 || count < 0 || count > size / 16 ||
                            rows < 1 || rows > 4 || columns < 1 || columns > 4 || dataType is not (0 or 1))
                            throw new InvalidDataException("Invalid D3D11 constant.");
                        w.Write(Name(field)); w.Write(offset); w.Write(count);
                        w.Write((byte)dataType); w.Write((byte)(kind == "Matrix" ? rows : columns));
                        Align(w, 4);
                    }
                }
                if (fields.Any(f => f["kind"].GetValue<string>() is not ("Matrix" or "Vector")))
                    throw new NotSupportedException("Only matrix and vector shader constants are supported.");
                Parameters("Matrix");
                Parameters("Vector");
                w.Write(0); w.Write(size); w.Write(1); // No structs, partial constant buffer
            }
        }
    }
}
