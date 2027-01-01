// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.RegularExpressions;
using F = Unilacrum.SnapshotField;

namespace Unilacrum.Prefabs;

internal sealed partial class ShaderLabCompiler
{
    sealed record Pass(string Name, string Mode, F State, string Source, bool Geometry = false,
        bool VertexLights = false, bool Shadows = false, Choice[]? Groups = null, string[]? Skip = null, string? Dependency = null,
        bool Tessellation = false);
    static string Quoted(string text, string key) => Regex.Match(text, @"\b" + key + "\\s+\"([^\"]+)\"").Groups[1].Value;
    static F Tags(string text)
    {
        string tags = Regex.Match(text, @"\bTags\s*\{([^}]*)\}").Groups[1].Value;
        var entries = Regex.Matches(tags, "\"([^\"]+)\"\\s*=\\s*\"([^\"]*)\"");
        return F.Group("m_Tags", "SerializedTagMap", [List("tags", "pair",
            entries.Select(m => Pair(m.Groups[1].Value, Text("second", m.Groups[2].Value))))]);
    }

    static F State(string name, string source)
    {
        // Pass properties are resolved at draw time. In particular one
        // compiled outline can serve materials with different cull/blend modes.
        var commands = Regex.Matches(source, @"(?m)^\s*(\w+)[ \t]+([^\r\n]+)")
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value.Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries));
        F Scalar(string field, float value, string property = "<noninit>") =>
            F.Group(field, "SerializedShaderFloatValue", [Float("val", value), Text("name", property)]);
        F Arg(string field, string command, float fallback, int index = 0)
        {
            if (!commands.TryGetValue(command, out var values) || index >= values.Length) return Scalar(field, fallback);
            string text = values[index];
            if (text.StartsWith('[') && text.EndsWith(']')) return Scalar(field, 0, text[1..^1]);
            text = text.ToUpperInvariant();
            if (command == "ColorMask" && text.All(c => "RGBA".Contains(c)))
                return Scalar(field, text.Aggregate(0, (bits, c) => bits | 8 >> "RGBA".IndexOf(c)));
            if (command == "BlendOp") return Scalar(field, text switch {
                "ADD" => 0, "SUB" => 1, "REVSUB" => 2, "MIN" => 3, "MAX" => 4, _ => Real(text)
            });
            if (command.StartsWith("Pass") || command.StartsWith("Fail") || command.StartsWith("ZFail"))
                return Scalar(field, text switch {
                    "KEEP" => 0, "ZERO" => 1, "REPLACE" => 2, "INCRSAT" => 3, "DECRSAT" => 4,
                    "INVERT" => 5, "INCRWRAP" => 6, "DECRWRAP" => 7, _ => Real(text)
                });
            return Scalar(field, text switch {
                "OFF" or "ZERO" or "KEEP" or "ADD" => 0, "ON" or "ONE" or "FRONT" => 1, "BACK" => 2,
                "DSTCOLOR" => 2, "SRCCOLOR" => 3, "ONEMINUSDSTCOLOR" => 4, "SRCALPHA" => 5,
                "ONEMINUSSRCCOLOR" => 6, "DSTALPHA" => 7, "ONEMINUSDSTALPHA" => 8, "SRCALPHASATURATE" => 9,
                "NEVER" => 1, "LESS" => 2, "EQUAL" => 3, "LEQUAL" => 4, "GREATER" => 5, "NOTEQUAL" => 6, "GEQUAL" => 7, "ALWAYS" => 8, "ONEMINUSSRCALPHA" => 10, _ => Real(text)
            });
        }
        var fields = new List<F> { Text("m_Name", name) };
        for (int i = 0; i < 8; i++)
        {
            F Blend(string field, string command, int index, float fallback) =>
                i == 0 ? Arg(field, command, fallback, index) : Scalar(field, fallback);
            fields.Add(F.Group("rtBlend" + i, "SerializedShaderRTBlendState", [
                Blend("srcBlend", "Blend", 0, 1), Blend("destBlend", "Blend", 1, 0),
                Blend("srcBlendAlpha", "Blend", 2, 1), Blend("destBlendAlpha", "Blend", 3, 0),
                Blend("blendOp", "BlendOp", 0, 0), Blend("blendOpAlpha", "BlendOp", 1, 0),
                Blend("colMask", "ColorMask", 0, 15)]));
        }
        fields.AddRange([Flag("rtSeparateBlend", false), Arg("zClip", "ZClip", 1), Arg("zTest", "ZTest", 4),
            Arg("zWrite", "ZWrite", 1), Arg("culling", "Cull", 2), Scalar("conservative", 0),
            Arg("offsetFactor", "Offset", 0), Arg("offsetUnits", "Offset", 0, 1), Arg("alphaToMask", "AlphaToMask", 0)]);
        foreach (string face in new[] { "", "Front", "Back" })
            fields.Add(F.Group("stencilOp" + face, "SerializedStencilOp", [
                Arg("pass", "Pass" + face, 0), Arg("fail", "Fail" + face, 0),
                Arg("zFail", "ZFail" + face, 0), Arg("comp", "Comp" + face, 8)]));
        fields.AddRange([Arg("stencilReadMask", "ReadMask", 255), Arg("stencilWriteMask", "WriteMask", 255),
            Arg("stencilRef", "Ref", 0), Scalar("fogStart", 0, "unity_FogStart"), Scalar("fogEnd", 0, "unity_FogEnd"),
            Scalar("fogDensity", 0, "unity_FogDensity"), F.Group("fogColor", "SerializedShaderVectorValue", [
                Scalar("x", 0), Scalar("y", 0), Scalar("z", 0), Scalar("w", 0), Text("name", "unity_FogColor")]),
            Int("fogMode", -1), Tags(source), Int("m_LOD", 0), Flag("lighting", false)]);
        return F.Group("m_State", "SerializedShaderState", fields);
    }

    const string Headers = """
        #include "HLSLSupport.cginc"
        #include "UnityShaderVariables.cginc"
        #include "UnityShaderUtilities.cginc"
        """;
    const string Platform = """
        #define UNITY_VERSION 600000
        #define SHADER_API_D3D11 1
        #define SHADER_TARGET 50
        #define UNITY_ENABLE_REFLECTION_BUFFERS 1
        #define UNITY_ENABLE_DETAIL_NORMALMAP 1
        #define UNITY_USE_DITHER_MASK_FOR_ALPHABLENDED_SHADOWS 1
        #define UNITY_PBS_USE_BRDF1 1
        #define UNITY_SPECCUBE_BOX_PROJECTION 1
        #define UNITY_SPECCUBE_BLENDING 1
        #define UNITY_LIGHT_PROBE_PROXY_VOLUME 0
        #define UNITY_LIGHTMAP_FULL_HDR 1
        #define UNITY_PLATFORM_SUPPORTS_DEPTH_FETCH 1
        """;

    // A shared pass sees the union of texture slots across its consumers,
    // just as a material shader sees all of its materials. Multi and authored
    // specializations never enter this path.
    Dictionary<string, Shader> PassLibraries()
    {
        var libraries = new Dictionary<string, Shader>();
        var uses = from shader in shaders.Values
                   from pass in shader.Passes
                   where pass.Dependency != null && shader.TextureFeatures != null
                   group (shader, pass) by pass.Dependency;
        foreach (var group in uses)
        {
            string path = Path.Combine(lilToonDirectory!, group.Key + ".shader");
            string meta = path + ".meta";
            if (!File.Exists(meta) || (File.GetAttributes(meta) & FileAttributes.ReparsePoint) != 0) continue;
            string? guid = File.ReadLines(meta).FirstOrDefault(l => l.StartsWith("guid: ", StringComparison.Ordinal))?[6..].Trim();
            if (!Guid.TryParseExact(guid, "N", out _) || guid!.Length != 32 ||
                shaders.Values.Any(s => string.Equals(s.AssetGuid, guid, StringComparison.OrdinalIgnoreCase))) continue;
            var features = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var use in group) features.UnionWith(use.shader.TextureFeatures!);
            string source = Source(path);
            var passes = group.Select(u => u.pass).DistinctBy(p => p.Name)
                .Select(p => p with { Dependency = null }).ToArray();
            libraries.Add(group.Key!, new Shader($"AvatarShader.{shaders.Count + libraries.Count}", source,
                [], passes, features, AssetGuid: guid));
        }
        return libraries;
    }

    internal void Build(IReadOnlySet<int>? failedJobs = null, Action<string>? warning = null)
    {
        string dir = Directory.CreateTempSubdirectory("ulac-liltoon-").FullName;
        try
        {
            if (lilToonDirectory != null) CopyLilToonFiles(lilToonDirectory, dir);
            var jobs = new Dictionary<string, int>();
            var libraries = PassLibraries();
            var inputs = shaders.Values.Concat(libraries.Values).ToArray();
            var all = inputs.Concat(BuiltinFallbacks(inputs)).ToArray();
            var tables = all.ToDictionary(s => s,
                s => Builtins.Concat(s.Passes.SelectMany(Dynamic).Distinct()).ToArray());
            var variants = new Dictionary<Pass, (int Id, int[] Keys)[]>(ReferenceEqualityComparer.Instance);
            foreach (var shader in all)
            {
                var keywords = tables[shader];
                if (shader.Passes.Length == 0) throw new NotSupportedException("No supported BRP passes in shader.");
                foreach (var pass in shader.Passes)
                {
                    if (pass.Mode == "GrabPass") continue;
                    var slots = pass.Dependency != null && libraries.TryGetValue(pass.Dependency, out var library)
                        ? library.TextureFeatures : shader.TextureFeatures;
                    string textureDefines = slots == null ? "" :
                        string.Concat(slots.Select(name => $"#ifndef {name}\n#define {name}\n#endif\n"));
                    variants[pass] = Options(pass, keywords).Select(keys =>
                    {
                        string defines = "#define UNITY_PASS_" + pass.Mode.ToUpperInvariant() + " 1\n";
                        if (pass.Mode == "ForwardBase") defines += "#define LIGHTPROBE_SH 1\n";
                        foreach (int i in keys) defines += "#define " + keywords[i] + " 1\n";
                        string source = Platform + "\n" + defines + textureDefines + pass.Source + "\n";
                        if (pass.Tessellation) source = "// ULAC_TESSELLATION\n" + source;
                        if (pass.Geometry) source = "// ULAC_GEOMETRY\n" + source;
                        if (!jobs.TryGetValue(source, out int id))
                        {
                            jobs.Add(source, id = jobs.Count);
                            File.WriteAllText(Path.Combine(dir, id + ".hlsl"), source);
                        }
                        return (id, keys);
                    }).ToArray();
                    if (variants[pass].Length == 0)
                        throw new NotSupportedException("All supported BRP variants were skipped.");
                }
            }
            compile(dir, jobs.Count);
            foreach (var shader in all)
            {
                if (failedJobs is { Count: > 0 })
                {
                    foreach (var pass in shader.Passes.Where(p => p.Mode != "GrabPass"))
                    {
                        var original = variants[pass];
                        var kept = original.Where(v => !failedJobs.Contains(v.Id)).ToArray();
                        if (kept.Length == original.Length) continue;
                        variants[pass] = kept;
                        warning?.Invoke($"Shader {shader.AssetGuid ?? shader.Key} {pass.Mode} pass kept {kept.Length}/{original.Length} variants.");
                    }
                }
                var keywords = tables[shader];
                var local = shader.Passes.SelectMany(p => p.Groups ?? []).Where(g => g.Local)
                    .SelectMany(g => g.Names).ToHashSet();
                IEnumerable<F> Use(Pass pass)
                {
                    if (pass.Dependency == null || !libraries.TryGetValue(pass.Dependency, out var library)) yield break;
                    string name = Quoted(library.Source, "Shader") + "/" + pass.Name;
                    yield return F.Group("usePass", "UsePass", [.. ShaderGuid(library.AssetGuid),
                        Int("m_Type", 1), Text("m_UseName", name), State("", "")]);
                }
                F Entry(Pass pass) => pass.Mode == "GrabPass"
                    ? Row("Pass", Int("m_Type", 2), Text("m_TextureName", pass.Name), pass.State, Tags(pass.Source))
                    : Row("Pass", [pass.State, Tags(""), .. Use(pass),
                    Stage(dir, variants[pass], "Vertex"), Stage(dir, variants[pass], "Fragment"),
                    .. pass.Geometry ? new[] { Stage(dir, variants[pass], "Geometry") } : Array.Empty<F>(),
                    .. pass.Tessellation ? new[] { Stage(dir, variants[pass], "Hull"), Stage(dir, variants[pass], "Domain") } : Array.Empty<F>()]);
                scene.Roots.Single().AddSnapshot(new ObjectSnapshot(shader.Key, "Shader", [
                    Text("name", Quoted(shader.Source, "Shader")),
                    .. ShaderGuid(shader.AssetGuid),
                    F.Group("m_PropInfo", "SerializedProperties", [List("m_Props", "SerializedProperty", shader.Properties)]),
                    Tags(shader.TagSource ?? shader.Source), Int("m_LOD", 0),
                    List("m_KeywordNames", "string", keywords.Select(k => Text("data", k))),
                    List("m_KeywordFlags", "UInt8", keywords.Select(k => UInt("data", local.Contains(k) ? 1u : 0u))),
                    Text("m_CustomEditorName", Quoted(shader.Source, "CustomEditor")),
                    Text("m_FallbackName", Quoted(shader.Source, "Fallback")),
                    List("passes", "Pass", shader.Passes.Select(Entry))]));
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
