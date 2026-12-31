// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using F = Unilacrum.SnapshotField;

namespace Unilacrum.Prefabs;

internal sealed partial class ShaderLabCompiler
{
    static F Stage(string dir, (int Id, int[] Keys)[] variants, string stage)
    {
        // A failed pass still occupies its original stage slots in Unity's player shader.
        if (variants.Length == 0)
            return F.Group(stage, "FailedD3D11", [List("attributes", "int", []), List("variants", "Variant", []),
                List("buffers", "Buffer", []), List("textures", "Texture", [])]);
        var fields = new List<F>();
        var rows = new List<F>();
        fields.Add(List("m_SerializedKeywordStateMask", "UInt16",
            variants.SelectMany(v => v.Keys).Distinct().Order().Select(k => UInt("data", (uint)k))));
        foreach (var (id, keys) in variants)
        {
            var variant = new List<F> { List("keywords", "int", keys.Select(i => Int("data", i))) };
            string path = Path.Combine(dir, id + (stage switch { "Vertex" => ".vert", "Fragment" => ".frag", "Geometry" => ".geom",
                "Hull" => ".hull", "Domain" => ".domain", _ => throw new ArgumentException(nameof(stage)) }));
            var bindings = Bindings(path);
            // The writer uses the first program's layout unless a variant
            // supplies its own. Stereo can change buffer sizes and slots.
            if (rows.Count == 0) fields.AddRange(bindings);
            else variant.AddRange(bindings);
            rows.Add(F.Group("data", "Variant", variant));
        }
        fields.Add(List("variants", "Variant", rows));
        return F.Group(stage, "D3D11", fields);
    }

    // Read the helper's D3DReflect report only. Shader bytecode stays opaque.
    static F[] Bindings(string path)
    {
        var attributes = new List<F>();
        var buffers = new SortedDictionary<int, (string Name, int Size, List<F> Fields)>();
        var textures = new List<(string Name, int Slot, int Dimension)>();
        var samplers = new Dictionary<string, int>();
        List<F>? constants = null;
        foreach (string line in File.ReadLines(path))
        {
            string[] parts = line.Split(' ');
            int N(int index) => int.Parse(parts[index], CultureInfo.InvariantCulture);
            string name = parts[1];
            switch (parts[0])
            {
                case "input":
                    attributes.Add(Int("data", name.ToUpperInvariant() switch {
                        "POSITION" => 0, "NORMAL" => 1, "TANGENT" => 2, "COLOR" => 3,
                        "TEXCOORD" when N(2) is >= 0 and < 8 => 4 + N(2),
                        _ => throw new NotSupportedException("Unsupported D3D11 vertex input.")
                    }));
                    break;
                case "buffer":
                    constants = [];
                    buffers.Add(N(2), (name, N(3), constants));
                    break;
                case "constant" when constants != null:
                    int type = N(4) switch {
                        3 => 0, 1 or 2 or 19 => 1, _ => throw new NotSupportedException("Unsupported D3D11 constant type.")
                    };
                    constants.Add(Row("Constant", Text("name", name), Int("offset", N(2)), Int("size", N(3)),
                        Int("type", type), Int("rows", N(5)), Int("columns", N(6)), Text("kind", N(7) switch {
                            0 or 1 => "Vector", 2 or 3 => "Matrix", _ => throw new NotSupportedException("Unsupported constant class.")
                        })));
                    break;
                case "texture":
                    textures.Add((name, N(2), N(3) switch {
                        4 => 2, 8 => 3, 9 => 4, 5 => 5, 10 => 6, _ => throw new NotSupportedException("Unsupported texture type.")
                    }));
                    break;
                case "sampler":
                    samplers.Add(name, N(2));
                    break;
                default: throw new InvalidDataException("Unexpected D3D11 binding record.");
            }
        }
        if (!buffers.Keys.SequenceEqual(Enumerable.Range(0, buffers.Count)))
            throw new NotSupportedException("Non-contiguous D3D11 constant buffers.");
        var inline = new List<F>();
        foreach (var (name, slot) in samplers)
        {
            // Legacy combined samplers (including non-array screen textures) reflect under the texture name.
            if (textures.Any(t => "sampler" + t.Name == name || t.Name == name)) continue;
            // Unity D3D11 encodes the filter in the low two bits and
            // the U/V/W clamp flags in bits 2, 4 and 6.
            int state = name.ToLowerInvariant() switch {
                "sampler_point_repeat" => 0,
                "sampler_linear_repeat" or "sampler_bilinear_repeat" => 1,
                "lil_sampler_trilinear_repeat" or "sampler_trilinear_repeat" => 2,
                "sampler_point_clamp" => 0x54,
                "lil_sampler_linear_clamp" or "sampler_linear_clamp" or "sampler_bilinear_clamp"
                    or "inlinesampler_bilinear_clamp_sampler" => 0x55,
                "sampler_trilinear_clamp" or "sampler_ltcgi_trilinear_clamp_sampler" => 0x56,
                _ => throw new NotSupportedException($"Unknown standalone sampler {name}.")
            };
            inline.Add(Row("Sampler", Int("slot", slot), Int("state", state)));
        }
        var code = File.ReadAllBytes(path + ".dxbc");
        if (!code.AsSpan().StartsWith("DXBC"u8)) throw new InvalidDataException("Expected a D3D11 program.");
        var program = new byte[38 + code.Length];
        program[0] = 2;
        program[1] = checked((byte)textures.Count);
        program[2] = checked((byte)buffers.Count);
        program[3] = checked((byte)samplers.Count);
        code.CopyTo(program, 38);
        return [
            F.Scalar("program", "bytes", program), List("attributes", "int", attributes),
            List("buffers", "Buffer", buffers.Values.Select(b => Row("Buffer", Text("name", b.Name),
                Int("size", b.Size), List("fields", "Constant", b.Fields)))),
            List("textures", "Texture", textures.Select(t => Row("Texture", Text("name", t.Name),
                Int("index", t.Slot), Int("sampler", samplers.GetValueOrDefault("sampler" + t.Name, samplers.GetValueOrDefault(t.Name, -1))),
                Int("dimension", t.Dimension), Flag("ms", false)))),
            List("inlineSamplers", "Sampler", inline)];
    }
}
