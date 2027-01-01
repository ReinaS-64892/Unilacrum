// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.IO;
using System.Linq;
using System.Text;

namespace Unilacrum.AssetBundle
{
    public static partial class PrefabBundleWriter
    {
        internal static void ValidateMetalShader(AndroidShader asset)
        {
            if (asset.File != null && asset != AndroidShader.MobileDiffuse && asset.File != "ToonLit")
                throw new NotSupportedException($"No iOS Metal implementation for {asset.Name}. Use VRChat/Mobile/Toon Lit or Diffuse.");
        }

        static readonly Lazy<string> MobileSource = new Lazy<string>(() =>
        {
            using var reader = new StreamReader(typeof(PrefabBundleWriter).Assembly.GetManifestResourceStream("Mobile.metal")!);
            return reader.ReadToEnd().Replace("\r\n", "\n");
        });

        // One forward pass, with the same program and parameter records for all three tiers.
        internal static byte[] MetalPass(BinaryWriter w, AndroidShader asset)
        {
            ValidateMetalShader(asset);
            var programs = new ShaderProgramTable();
            bool toon = asset.File == "ToonLit";
            var names = new[] { "VGlobals", "unity_ObjectToWorld", "unity_MatrixVP", "_MainTex_ST",
                "_WorldSpaceLightPos0", "_LightColor0", "unity_SHAr", "unity_SHAg", "unity_SHAb",
                "_MainTex", "unity_WorldToObject" };
            int size = toon ? 224 : 288;
            int count = names.Length - (toon ? 1 : 0);
            w.Write(count);
            foreach (int i in Enumerable.Range(0, count).OrderBy(i => names[i], StringComparer.Ordinal))
            {
                Text(w, names[i]); w.Write(i);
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
                int type = vertex ? 23 : 24;
                int param = programs.Add(b =>
                {
                    b.Write(vertex ? 2 : 1);
                    b.Write(0L); b.Write(0L);
                    if (vertex) { Text(b, names[0]); b.Write(size); b.Write(0L); }
                    b.Write(0);
                });
                int program = programs.Add(b => MetalProgram(b, vertex, toon, type));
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
                    w.Write(9); w.Write(0); w.Write(0); // _MainTex, texture and sampler slot 0
                    w.Write(false); w.Write((byte)2); Align(w, 4);
                }
                w.Write(0);
                if (vertex)
                {
                    w.Write(1); w.Write(0); // VGlobals
                    w.Write(toon ? 2 : 3);
                    Parameter(1, 0); Parameter(2, 64);
                    if (!toon) Parameter(10, 224);
                    w.Write(6);
                    for (int i = 0; i < 6; i++) Parameter(i + 3, 128 + i * 16);
                    w.Write(0); w.Write(size); w.Write(1);
                    w.Write(1); w.Write(0); w.Write(0); w.Write(1);
                }
                else w.Write(0L);
                w.Write(0L); w.Write(0); // UAVs, separate samplers, keyword mask
            }
        }

        static void MetalProgram(BinaryWriter b, bool vertex, bool toon, int type)
        {
            var defines = $"#define VERTEX_STAGE {(vertex ? 1 : 0)}\n#define TOON_LIT {(toon ? 1 : 0)}\n";
            byte[] source = Encoding.UTF8.GetBytes(defines + MobileSource.Value);
            byte[] entry = Encoding.ASCII.GetBytes("xlatMtlMain\0");
            b.Write(type); b.Write(0L); b.Write(0L); b.Write(0);
            // Unity 6000.0 iOS Metal header. Offsets are relative to the magic word.
            const int header = 48;
            b.Write(header + entry.Length + source.Length);
            b.Write(0xf00dcafeu); b.Write(header); b.Write(7); b.Write(header + entry.Length);
            b.Write(0L); b.Write(0L); b.Write(0); b.Write(37); b.Write(-1); b.Write(0);
            b.Write(entry); b.Write(source); Align(b, 4);
            if (vertex)
            {
                b.Write(toon ? 0x19 : 0x13); b.Write(3);
                b.Write(0); b.Write(13); // POSITION
                b.Write(toon ? 3 : 1); b.Write(14); // COLOR or NORMAL
                b.Write(4); b.Write(15); // TEXCOORD0
            }
            else b.Write(0L);
        }
    }
}
