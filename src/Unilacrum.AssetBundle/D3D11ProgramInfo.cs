// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Buffers.Binary;
using System.Text;

namespace Unilacrum.AssetBundle
{
    // Read only Direct3D metadata from the locally compiled ShaderData returned
    // by CompileVariant. The original program bytes pass through unchanged.
    internal readonly struct D3D11ProgramInfo
    {
        internal readonly int Arithmetic, Textures, Flow, Temps;
        internal readonly int[] Attributes;

        D3D11ProgramInfo(int arithmetic, int textures, int flow, int temps, int[] attributes)
            => (Arithmetic, Textures, Flow, Temps, Attributes) = (arithmetic, textures, flow, temps, attributes);

        static int Word(ReadOnlySpan<byte> bytes, int offset)
            => BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(offset, 4));

        internal static D3D11ProgramInfo Measure(ReadOnlySpan<byte> program, int[] attributes)
        {
            var fallback = new D3D11ProgramInfo(0, 0, 0, 0, attributes);
            // Captures can have a platform prefix before the DXBC container.
            int start = program.IndexOf(Encoding.ASCII.GetBytes("DXBC"));
            if (start < 0) return fallback;
            var data = program.Slice(start);
            if (data.Length < 32 || Word(data, 24) != data.Length) return fallback;
            int count = Word(data, 28);
            if (count < 0 || count > (data.Length - 32) / 4) return fallback;
            ReadOnlySpan<byte> code = default;
            for (int i = 0; i < count; i++)
            {
                int offset = Word(data, 32 + 4 * i);
                if (offset < 32 + 4 * count || offset > data.Length - 8) return fallback;
                int size = Word(data, offset + 4);
                if (size < 0 || size > data.Length - offset - 8) return fallback;
                var chunk = data.Slice(offset + 8, size);
                switch (Word(data, offset))
                {
                    case 0x4e475349: // ISGN
                        if (attributes.Length > 1) attributes = InputOrder(chunk, attributes);
                        break;
                    case 0x52444853: // SHDR
                    case 0x58454853: // SHEX
                        code = chunk;
                        break;
                }
            }
            if (code.Length < 8 || code.Length % 4 != 0 || Word(code, 4) != code.Length / 4) return fallback;

            // Direct3D tokenized program format. Skip operands and custom data,
            // counting each instruction once regardless of its vector width.
            int arithmetic = 0, textures = 0, flow = 0, temps = 0;
            for (int pos = 8; pos < code.Length;)
            {
                int token = Word(code, pos);
                int op = token & 0x7ff;
                int words = (token >> 24) & 0x7f;
                if (op == 53) // CUSTOMDATA has a separate length word
                {
                    if (code.Length - pos < 8) return fallback;
                    words = Word(code, pos + 4);
                    if (words < 2) return fallback;
                }
                if (words < 1 || words > (code.Length - pos) / 4) return fallback;
                switch (op)
                {
                    case 104: // DCL_TEMPS
                        if (words != 2) return fallback;
                        temps = Word(code, pos + 4);
                        if (temps < 0) return fallback;
                        break;
                    case 31 or 48 or 76: // IF, LOOP, SWITCH
                        flow++;
                        break;
                    case 45 or 46 or (>= 69 and <= 74) or 109 or (>= 126 and <= 128): // loads, samples, gathers
                        textures++;
                        break;
                    case 0 or 1 or (>= 14 and <= 17) or (>= 24 and <= 26) or 29 or 30 or
                        (>= 32 and <= 42) or 47 or (>= 49 and <= 52) or 56 or 57 or 59 or 60 or
                        (>= 64 and <= 68) or 75 or (>= 77 and <= 85) or 87 or 129:
                        arithmetic++;
                        break;
                }
                pos += words * 4;
            }
            return new D3D11ProgramInfo(arithmetic, textures, flow, temps, attributes);
        }

        // CompileVariant reports attributes in channel order. Player bindings
        // follow the input signature. Accept only a permutation of the capture.
        static int[] InputOrder(ReadOnlySpan<byte> signature, int[] inputs)
        {
            if (signature.Length < 8 || Word(signature, 0) != inputs.Length) return inputs;
            int first = Word(signature, 4);
            if (first < 8 || inputs.Length > (signature.Length - first) / 24) return inputs;
            var ordered = new int[inputs.Length];
            for (int i = 0; i < ordered.Length; i++)
            {
                int row = first + i * 24;
                int offset = Word(signature, row);
                if (offset < 0 || offset >= signature.Length) return inputs;
                int length = signature.Slice(offset).IndexOf((byte)0);
                if (length < 1 || length > 8) return inputs;
                string name = Encoding.ASCII.GetString(signature.Slice(offset, length));
                int index = Word(signature, row + 4);
                int attr = (name.ToUpperInvariant(), index) switch
                {
                    ("POSITION", 0) => 0,
                    ("NORMAL", 0) => 1,
                    ("TANGENT", 0) => 2,
                    ("COLOR", 0) => 3,
                    ("TEXCOORD", >= 0 and < 8) => 4 + index,
                    _ => -1
                };
                if (Array.IndexOf(inputs, attr) < 0 || Array.IndexOf(ordered, attr, 0, i) >= 0) return inputs;
                ordered[i] = attr;
            }
            return ordered;
        }
    }
}
