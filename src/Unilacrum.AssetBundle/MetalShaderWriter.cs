// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.IO;
using System.Linq;
using System.Text;

namespace Unilacrum.AssetBundle
{
    internal sealed class MetalStage
    {
        internal string Source = "";
        internal int[] Channels = Array.Empty<int>();
        internal sealed class Buffer
        {
            internal string Name = "";
            internal int Slot, Size;
            internal (string Name, int Offset, bool Matrix)[] Fields = Array.Empty<(string, int, bool)>();
        }
        internal Buffer[] Buffers = Array.Empty<Buffer>();
    }

    public static partial class PrefabBundleWriter
    {
        // Only the player layout is generated here. SPIRV-Cross supplies the MSL and its bindings.
        internal static byte[] MetalPass(BinaryWriter w, MetalStage[] stages)
        {
            var programs = new ShaderProgramTable();
            var names = stages.SelectMany(s => s.Buffers)
                .SelectMany(b => b.Fields.Select(f => f.Name).Prepend(b.Name)).Append("_MainTex")
                .Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal)
                .Select((name, index) => (name, index)).ToDictionary(p => p.name, p => p.index);
            w.Write(names.Count);
            foreach (var pair in names.OrderBy(p => p.Value))
            {
                Text(w, pair.Key); w.Write(pair.Value);
            }
            w.Write(0);
            OpaquePassState(w, doubleSided: false, forward: true);
            w.Write(6);
            Stage(true);
            Stage(false);
            w.Write(new byte[4 * 12 * 4]); // Empty geometry, hull, domain and ray tracing
            w.Write(0);
            Text(w, ""); Text(w, ""); Text(w, "");
            w.Write(0);

            return programs.ToArray();

            void Parameter(int name, int offset)
            {
                w.Write(name); w.Write(offset); w.Write(0);
                w.Write((byte)0); w.Write((byte)4); Align(w, 4);
            }

            void Stage(bool vertex)
            {
                var stage = stages[vertex ? 0 : 1];
                int type = vertex ? 23 : 24;
                int param = programs.Add(b =>
                {
                    b.Write(stage.Buffers.Length + 1);
                    b.Write(0L); b.Write(0L);
                    foreach (var buffer in stage.Buffers) { Text(b, buffer.Name); b.Write(buffer.Size); b.Write(0L); }
                    b.Write(0);
                });
                int program = programs.Add(b => MetalProgram(b, stage, type));
                w.Write(0);
                w.Write(4);
                for (int tier = 0; tier < 3; tier++)
                {
                    w.Write(1); w.Write(program); w.Write(0); w.Write(33L); w.Write(type);
                }
                w.Write(0);
                w.Write(4);
                for (int tier = 0; tier < 3; tier++) { w.Write(1); w.Write(param); }
                w.Write(0);

                w.Write(0L); // Loose vectors and matrices
                w.Write(vertex ? 0 : 1);
                if (!vertex)
                {
                    w.Write(names["_MainTex"]); w.Write(0); w.Write(0); // _MainTex, texture and sampler slot 0
                    w.Write(false); w.Write((byte)2); Align(w, 4);
                }
                w.Write(0);
                w.Write(stage.Buffers.Length);
                foreach (var buffer in stage.Buffers)
                {
                    w.Write(names[buffer.Name]);
                    foreach (bool matrix in new[] { true, false })
                    {
                        w.Write(buffer.Fields.Count(f => f.Matrix == matrix));
                        foreach (var f in buffer.Fields.Where(f => f.Matrix == matrix))
                            Parameter(names[f.Name], f.Offset);
                    }
                    w.Write(0); w.Write(buffer.Size); w.Write(1);
                }
                w.Write(stage.Buffers.Length);
                foreach (var buffer in stage.Buffers)
                {
                    w.Write(names[buffer.Name]); w.Write(buffer.Slot); w.Write(1);
                }
                w.Write(0L); w.Write(0); // UAVs, separate samplers, keyword mask
            }
        }

        static void MetalProgram(BinaryWriter b, MetalStage stage, int type)
        {
            byte[] source = Encoding.UTF8.GetBytes(stage.Source);
            byte[] entry = Encoding.ASCII.GetBytes("xlatMtlMain\0");
            b.Write(type); b.Write(0L); b.Write(0L); b.Write(0);
            // Unity 6000.0 iOS Metal header. Offsets are relative to the magic word.
            const int header = 48;
            b.Write(header + entry.Length + source.Length);
            b.Write(0xf00dcafeu); b.Write(header); b.Write(7); b.Write(header + entry.Length);
            b.Write(0L); b.Write(0L); b.Write(0); b.Write(37); b.Write(-1); b.Write(0);
            b.Write(entry); b.Write(source); Align(b, 4);
            b.Write(stage.Channels.Aggregate(0, (mask, channel) => mask | (1 << channel)));
            b.Write(stage.Channels.Length);
            for (int i = 0; i < stage.Channels.Length; i++)
            {
                b.Write(stage.Channels[i]); b.Write(13 + i);
            }
        }
    }
}
