// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.RegularExpressions;
using F = Unilacrum.SnapshotField;

namespace Unilacrum.Prefabs;

internal sealed partial class LilToon
{
    sealed record Pass(string Name, string Mode, F State, string Source, bool Geometry = false,
        bool VertexLights = false, bool Shadows = false, Choice[]? Groups = null, string[]? Skip = null, string? Dependency = null);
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

    static string Directives(string program) => string.Join("\n", program.Split('\n').Select(s => s.Trim())
        .Where(s => s.StartsWith("#define ", StringComparison.Ordinal) || s.StartsWith("#include ", StringComparison.Ordinal)));

    // Specialize Multi on the material's saved keywords. Only identifiers
    // present in the shader's own local feature declarations can be emitted.
    static IEnumerable<string> Features(string source) =>
        Regex.Matches(source, @"(?m)^[ \t]*#pragma[ \t]+shader_feature_local[ \t]+([A-Za-z_]\w*)\b")
            .Select(m => m.Groups[1].Value);

    static string[] MaterialFeatures(string source, Unilacrum.ComponentValue mat)
    {
        var saved = mat.Values("m_ValidKeywords").SingleOrDefault()?.Items.Select(i => i.Scalar)
            ?? mat.Values("m_ShaderKeywords").SingleOrDefault()?.Scalar.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            ?? [];
        return Features(source).Intersect(saved, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }

    // These families define their own passes. The second grab in the blur
    // variant must capture the result of FORWARD_BLUR, not the initial image.
    static IEnumerable<Pass> RefractivePasses(string source, string[] features)
    {
        bool forward = false;
        foreach (Match part in Regex.Matches(source, @"\bGrabPass\s*\{\s*(?:""(\w+)"")?\s*\}|\bName\s+""(\w+)"""))
        {
            if (!part.Groups[2].Success)
            {
                yield return new Pass(part.Groups[1].Value, "GrabPass", State("", ""), "");
                continue;
            }
            string name = part.Groups[2].Value;
            if (name == "META") continue;
            forward |= name == "FORWARD";
            yield return ReadPass(source, name, features);
        }
        if (!forward) throw new NotSupportedException("Missing lilToon forward pass.");
    }

    static IEnumerable<Pass> SurfacePasses(string source, bool outline, string[] features)
    {
        foreach (string name in new[] { "FORWARD", "FORWARD_ADD" })
        {
            yield return ReadPass(source, name, features);
            if (outline) yield return ReadPass(source, name + "_OUTLINE", features);
            foreach (string suffix in new[] { "_FUR_PRE", "_FUR" })
                if (Regex.IsMatch(source, @"\bName\s+""" + name + suffix + "\""))
                    yield return ReadPass(source, name + suffix, features);
        }
        yield return ReadPass(source, "SHADOW_CASTER", features);
    }

    static Pass ReadPass(string source, string name, string[]? features = null)
    {
        string shared = string.Join("\n", Regex.Matches(source, @"HLSLINCLUDE(.*?)ENDHLSL", RegexOptions.Singleline)
            .Select(m => m.Groups[1].Value));
        string common = Directives(shared);
        var match = Regex.Match(source, "\\bName\\s+\"" + Regex.Escape(name) + "\"(.*?)HLSLPROGRAM(.*?)ENDHLSL", RegexOptions.Singleline);
        string state = match.Groups[1].Value, program = match.Groups[2].Value;
        string mode = Regex.Match(state, "\"LightMode\"\\s*=\\s*\"(\\w+)\"").Groups[1].Value;
        bool geometry = Regex.IsMatch(program, @"#pragma\s+geometry\s+geom\b");
        if (mode is not ("ForwardBase" or "ForwardAdd" or "ShadowCaster") ||
            !Regex.IsMatch(program, @"#pragma\s+vertex\s+vert\b") || !Regex.IsMatch(program, @"#pragma\s+fragment\s+frag\b") ||
            Regex.IsMatch(program, @"#pragma\s+(hull|domain)\b") ||
            !geometry && Regex.IsMatch(program, @"#pragma\s+geometry\b"))
            throw new NotSupportedException($"Unsupported lilToon BRP pass {name}.");
        bool emission = features != null && Features(program).Contains("_EMISSION");
        string defines = features is { Length: > 0 }
            ? string.Concat(Features(program).Intersect(features, StringComparer.Ordinal).Where(k => k != "_EMISSION").Select(k => "#define " + k + " 1\n"))
            : "";
        return new(name, mode, State(name, state), defines + common + "\n" + Headers + "\n" + Directives(program), geometry,
            VertexLights: common.Contains("LIL_OPTIMIZE_USE_VERTEXLIGHT"),
            Shadows: mode == "ForwardBase" && program.Contains("multi_compile_fwdbase") ||
                program.Contains("multi_compile_fwdadd_fullshadows"),
            Groups: emission ? [new Choice(true, ["", "_EMISSION"])] : [],
            Skip: Skipped(shared + "\n" + program));
    }

    IEnumerable<Pass> Passes(string source)
    {
        if (Quoted(source, "Shader") == "_lil/[Optional] lilToonFakeShadow")
        {
            yield return ReadPass(source, "FORWARD");
            yield break;
        }
        var sources = new Dictionary<string, string>();
        foreach (Match use in Regex.Matches(source, "\\bUsePass\\s+\"([^\"]+)\""))
        {
            string[] parts = use.Groups[1].Value.Split('/');
            if (parts.Length != 3 || parts[0] != "Hidden")
                throw new NotSupportedException("Unsupported lilToon UsePass family.");
            string file = parts[1] switch {
                "lilToonFur" => "lts_fur",
                "lilToonFurCutout" => "lts_fur_cutout",
                "lilToonFurTwoPass" => "lts_fur_two",
                "ltspass_opaque" or "ltspass_cutout" or "ltspass_transparent" or
                    "ltspass_lite_opaque" or "ltspass_lite_cutout" or "ltspass_lite_transparent" => parts[1],
                _ => throw new NotSupportedException("Unsupported lilToon UsePass family.")
            };
            if (parts[2] == "META") continue;
            if (!sources.TryGetValue(file, out var body))
                sources.Add(file, body = Source(Path.Combine(package, file + ".shader")));
            if (Quoted(body, "Shader") != "Hidden/" + parts[1]) throw new InvalidDataException("Inconsistent UsePass target.");
            yield return ReadPass(body, parts[2]) with { Dependency = file };
        }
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
                   where pass.Dependency != null
                   group (shader, pass) by pass.Dependency;
        foreach (var group in uses)
        {
            string path = Path.Combine(package, group.Key + ".shader");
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

    internal static void CopyLilToonFiles(string package, string dir)
    {
        string includes = Path.Combine(package, "Includes");
        File.Copy(Path.Combine(package, "..", "LICENSE"), Path.Combine(dir, "liltoon-license.txt"));
        string notices = Path.Combine(package, "..", "Third Party Notices.md");
        if (File.Exists(notices))
            File.Copy(notices, Path.Combine(dir, "liltoon-notices.md"));
        foreach (string path in Directory.EnumerateFiles(includes, "*.hlsl"))
        {
            string file = Path.GetFileName(path);
            if (file.StartsWith("lil_", StringComparison.Ordinal) || file == "openlit_core.hlsl")
                File.Copy(path, Path.Combine(dir, file));
        }
        string volumes = "VRC Light Volumes";
        if (Directory.Exists(Path.Combine(includes, volumes)))
        {
            string source = Path.Combine(includes, volumes);
            string target = Directory.CreateDirectory(Path.Combine(dir, volumes)).FullName;
            string header = Path.Combine(source, "LightVolumes.cginc");
            File.Copy(header, Path.Combine(target, "LightVolumes.cginc"));
            File.Copy(Path.Combine(source, "license.txt"), Path.Combine(target, "license.txt"));
            // Older Light Volumes headers are self-contained.
            const string config = "LightVolumesBuildConfig.cginc";
            string path = Path.Combine(source, config);
            if (File.Exists(path) || new FileInfo(path).LinkTarget != null ||
                File.ReadAllText(header).Contains(config, StringComparison.Ordinal))
                File.Copy(path, Path.Combine(target, config));
        }
    }

    internal void Build()
    {
        string dir = Directory.CreateTempSubdirectory("ulac-liltoon-").FullName;
        try
        {
            if (usesLilToon) CopyLilToonFiles(package, dir);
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
                    .. pass.Geometry ? new[] { Stage(dir, variants[pass], "Geometry") } : Array.Empty<F>()]);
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
