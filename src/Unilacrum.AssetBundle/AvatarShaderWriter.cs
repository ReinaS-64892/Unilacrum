// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using K4os.Compression.LZ4;

namespace Unilacrum.AssetBundle
{
    // Single unlit pass for Beacon and AvatarDiffuse in checks/LocalAvatar.
    // Only the two authored stages come from the scene. No shader asset or
    // serialized player object is used as a template.
    public static partial class PrefabBundleWriter
    {
        const string BeaconShaderName = "Unilacrum/Beacon";
        const string DiffuseShaderName = "Unilacrum/AvatarDiffuse";
        const int VertexProgram = 15, FragmentProgram = 17, GeometryProgram = 19;

        // Two 4x4 matrices, a color, and optionally _MainTex_ST.
        static int GlobalsSize(bool diffuse) => diffuse ? 160 : 144;

        static void AvatarShader(BinaryWriter w, ObjectSnapshot shader)
        {
            bool diffuse = shader.Key == DiffuseShaderName;
            if (shader.TypeName != "Shader" || (!diffuse && shader.Key != BeaconShaderName))
                throw new InvalidDataException("Expected a Local Test shader snapshot.");
            ReadOnlyMemory<byte> Program(string stage)
            {
                var fields = shader.Fields.Where(f => f.Name == stage).ToArray();
                if (fields.Length != 1) throw new InvalidDataException($"Expected exactly one {stage} stage.");
                var field = fields[0];
                var bytes = field.GetValue<ReadOnlyMemory<byte>>();
                if (field.TypeName != "D3D11" || bytes.IsEmpty)
                    throw new InvalidDataException("Expected a compiled D3D11 stage.");
                return bytes;
            }
            byte[] blob = ShaderProgramBlob(Program("Vertex"), Program("Fragment"), diffuse);
            Text(w, "");
            w.Write(diffuse ? 2 : 1);
            Text(w, "_Color"); Text(w, "Color");
            w.Write(0); // Attributes
            w.Write(0); // Color
            w.Write(0); // Flags
            for (int i = 0; i < 4; i++) w.Write(1f);
            Text(w, ""); w.Write(1); // No texture
            if (diffuse)
            {
                Text(w, "_MainTex"); Text(w, "Diffuse");
                w.Write(0); w.Write(4); w.Write(0); // Texture, no attributes or flags
                w.Write(0L); w.Write(0L);
                Text(w, "white"); w.Write(2);
            }

            w.Write(1); // Subshaders
            w.Write(1); // Passes
            w.Write(diffuse ? 6 : 4); // Names in ordinal order, values index the parameter layout
            Text(w, "$Globals"); w.Write(0);
            Text(w, "_Color"); w.Write(diffuse ? 5 : 3);
            if (diffuse)
            {
                Text(w, "_MainTex"); w.Write(4);
                Text(w, "_MainTex_ST"); w.Write(1);
            }
            Text(w, "unity_MatrixVP"); w.Write(diffuse ? 3 : 2);
            Text(w, "unity_ObjectToWorld"); w.Write(diffuse ? 2 : 1);
            w.Write(0); // Normal pass
            OpaquePassState(w, doubleSided: diffuse);
            w.Write(6); // Vertex and fragment programs
            ShaderStage(w, VertexProgram, 1, diffuse);
            ShaderStage(w, FragmentProgram, 2, diffuse);
            // Geometry, hull, domain and ray tracing have empty program and parameter lists.
            for (int i = 0; i < 4; i++) w.Write(new byte[12 * 4]);
            w.Write(0); // No instancing variants
            Text(w, ""); Text(w, ""); Text(w, "");
            w.Write(0); // Pass tags
            w.Write(0); // Subshader tags
            w.Write(0); // LOD

            w.Write(0); // No keyword variants
            w.Write(0); // Keyword flags
            Text(w, shader.Key);
            Text(w, ""); Text(w, ""); // No custom editor or fallback
            w.Write(0); w.Write(0); w.Write(0); // Dependencies, pipeline editors, flags
            WriteShaderPrograms(w, blob, 2, shader.Key);
        }

        internal static ReadOnlyMemory<byte> CompressShader(byte[] blob)
        {
            var compressed = new byte[LZ4Codec.MaximumOutputSize(blob.Length)];
            int size = LZ4Codec.Encode(blob, compressed, LZ4Level.L09_HC);
            if (size <= 0) throw new InvalidDataException("Cannot encode shader programs.");
            return compressed.AsMemory(0, size);
        }

        // A single final LZ4 sequence of literals needs no match search.
        // The shader reader still receives a valid LZ4 block, even for a
        // multiple of 255 where the extension needs a final zero byte.
        internal static ReadOnlyMemory<byte> LiteralShader(byte[] blob)
        {
            int remaining = blob.Length - 15;
            int header = remaining < 0 ? 1 : 2 + remaining / 255;
            var block = new byte[checked(header + blob.Length)];
            block[0] = (byte)(Math.Min(15, blob.Length) << 4);
            if (remaining >= 0)
            {
                block.AsSpan(1, header - 2).Fill(255);
                block[header - 1] = (byte)(remaining % 255);
            }
            blob.CopyTo(block, header);
            return block;
        }

        static void WriteShaderPrograms(BinaryWriter w, byte[] blob, int stageCount, string name, SnapshotField? guid = null,
            IReadOnlyList<long>? dependencies = null, int platform = 4)
        {
            var compressed = (w as RecordWriter)?.EncodeLocalShader?.Invoke(blob) ?? CompressShader(blob);
            int size = compressed.Length;
            w.Write(1); w.Write(platform); // D3D11 or GLES3
            foreach (int value in new[] { 0, size, blob.Length })
            {
                w.Write(1); w.Write(1); w.Write(value); // One segment per platform
            }
            w.Write(size); w.Write(compressed.Span);
            Align(w, 4);
            w.Write(1); w.Write(stageCount);
            w.Write(dependencies?.Count ?? 0);
            if (dependencies != null)
                foreach (long path in dependencies) Reference(w, path);
            w.Write(0); // No non-modifiable textures
            w.Write(1); // Baked
            if (guid == null)
            {
                // Generated programs and older snapshots have no source .meta.
                using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(
                    System.Security.Cryptography.HashAlgorithmName.SHA256);
                hash.AppendData(System.Text.Encoding.UTF8.GetBytes(name + "\0"));
                hash.AppendData(blob);
                w.Write(hash.GetHashAndReset(), 0, 16);
            }
            else
            {
                if (guid.TypeName != "GUID" || guid.Children.Count != 4)
                    throw new InvalidDataException("Expected a shader asset GUID.");
                for (int i = 0; i < 4; i++)
                    w.Write(checked((uint)guid[$"data[{i}]"].GetValue<ulong>()));
            }
        }

        static void OpaquePassState(BinaryWriter w, bool doubleSided, bool forward = false)
        {
            void Scalar(float value, string name = "<noninit>")
            {
                w.Write(value); Text(w, name);
            }
            Text(w, forward ? "FORWARD" : "");
            for (int target = 0; target < 8; target++)
            {
                Scalar(1); Scalar(0); Scalar(1); Scalar(0); // Src, dst
                Scalar(0); Scalar(0); Scalar(15); // Add, all color channels
            }
            w.Write(0); // Shared blend state
            Scalar(1); Scalar(4); Scalar(1); Scalar(doubleSided ? 0 : 2);
            Scalar(0); Scalar(0); Scalar(0); Scalar(0);
            for (int i = 0; i < 3; i++)
            {
                Scalar(0); Scalar(0); Scalar(0); Scalar(8); // Stencil keep, always
            }
            Scalar(255); Scalar(255); Scalar(0);
            Scalar(0, "unity_FogStart"); Scalar(0, "unity_FogEnd"); Scalar(0, "unity_FogDensity");
            Scalar(0); Scalar(0); Scalar(0); Scalar(0); Text(w, "unity_FogColor");
            w.Write(-1); // No fog override
            w.Write(0); // Program ID
            w.Write(forward ? 1 : 0);
            if (forward) { Text(w, "LIGHTMODE"); Text(w, "FORWARDBASE"); }
            w.Write(0); w.Write(0); // LOD and lighting
        }

        static void ShaderStage(BinaryWriter w, int type, int blobIndex, bool diffuse)
        {
            void SharedTier()
            {
                w.Write(4);
                w.Write(0); w.Write(0); w.Write(0); // No tier-specific lists
                w.Write(1); // One program shared across tiers
            }
            w.Write(0); // No editor subprograms
            SharedTier();
            w.Write(blobIndex);
            w.Write(0); // Keywords
            w.Write(0xfebL); // Shader target 3.5
            w.Write(type);
            SharedTier();
            w.Write(0); // Common parameter blob

            // Bind only the part of the shared constant buffer used by this stage.
            void Parameter(int name, int offset)
            {
                w.Write(name); w.Write(offset); w.Write(0);
                w.Write((byte)0); w.Write((byte)4);
                Align(w, 4);
            }
            bool vertex = type == VertexProgram;
            w.Write(0); w.Write(0); // Loose vectors and matrices
            w.Write(diffuse && !vertex ? 1 : 0);
            if (diffuse && !vertex)
            {
                w.Write(4); w.Write(0); w.Write(0); // _MainTex, t0, s0
                w.Write(false); w.Write((byte)2); Align(w, 4);
            }
            w.Write(0); // Buffers
            w.Write(1); w.Write(0); // $Globals
            w.Write(vertex ? 2 : 0);
            if (vertex) { Parameter(diffuse ? 2 : 1, 0); Parameter(diffuse ? 3 : 2, 64); }
            w.Write(vertex && !diffuse ? 0 : 1);
            if (!vertex) Parameter(diffuse ? 5 : 3, 128);
            else if (diffuse) Parameter(1, 144);
            w.Write(0); w.Write(GlobalsSize(diffuse)); w.Write(1); // No structs, partial constant buffer
            w.Write(1); w.Write(0); w.Write(0); w.Write(1); // b0
            w.Write(0); w.Write(0); // UAVs and samplers
            w.Write(0); // No keyword mask
        }

        static byte[] ShaderProgramBlob(ReadOnlyMemory<byte> vertex, ReadOnlyMemory<byte> fragment, bool diffuse)
        {
            var table = new ShaderProgramTable();
            table.Add(w =>
            {
                w.Write(2); // Global parameters and constant buffer
                w.Write(0); w.Write(0); w.Write(0); w.Write(0);
                Text(w, "$Globals"); w.Write(GlobalsSize(diffuse));
                w.Write(0); w.Write(0); w.Write(0);
            });
            void Stage(BinaryWriter w, int type, ReadOnlyMemory<byte> program)
            {
                bool position = type == VertexProgram;
                w.Write(type);
                w.Write(position ? (diffuse ? 9 : 8) : 0);
                w.Write(0); w.Write(0); w.Write(position || diffuse ? 2 : 0);
                w.Write(0); // Keywords
                w.Write(program.Length); w.Write(program.Span);
                Align(w, 4);
                if (position)
                {
                    w.Write(diffuse ? 0x11 : 1); w.Write(diffuse ? 2 : 1);
                    w.Write(0); w.Write(0); // POSITION
                    if (diffuse) { w.Write(4); w.Write(5); } // UV0 to TEXCOORD0
                }
                else { w.Write(0); w.Write(0); }
            }
            table.Add(w => Stage(w, VertexProgram, vertex));
            table.Add(w => Stage(w, FragmentProgram, fragment));
            return table.ToArray();
        }
    }
}
