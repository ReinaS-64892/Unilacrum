// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.RegularExpressions;
using V = Unilacrum.ComponentValue;

namespace Unilacrum.Prefabs;

internal sealed partial class LilToon
{
    // Work on ShaderLab tokens only. Keep program bodies opaque, including
    // HLSL braces, preprocessor branches and names that resemble pass commands.
    static readonly Regex ProgramToken = new("""
        \G\s*(?:(?<block>CGPROGRAM|CGINCLUDE|HLSLPROGRAM|HLSLINCLUDE)\b(?<body>.*?)\b(?<end>ENDCG|ENDHLSL)\b|(?<text>"[^"]*")|(?<token>\[[\w.]+\]|[\w.+-]+|[{},=]))
        """, RegexOptions.Singleline | RegexOptions.CultureInvariant);

    static readonly Regex FeatureDirective = new(
        @"(?m)^[ \t]*#\s*pragma[ \t]+(?<kind>shader_feature|multi_compile)(?<local>_local)?(?:_vertex|_fragment)?[ \t]+([^\r\n]+)");

    static string[] ProgramFeatures(string source, V mat)
    {
        var saved = mat.Values("m_ValidKeywords").SingleOrDefault()?.Items.Select(i => i.Scalar)
            ?? mat.Values("m_ShaderKeywords").SingleOrDefault()?.Scalar.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            ?? [];
        return FeatureDirective.Matches(source).SelectMany(m => m.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(k => Regex.IsMatch(k, @"^[A-Za-z_]\w*$") && k is not ("_" or "__"))
            .Intersect(saved, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }

    static Pass[]? ProgramPasses(string source, string directory, string[] features, out string? tags)
    {
        tags = "";
        var sub = Regex.Match(source, @"\bSubShader\s*\{", RegexOptions.IgnoreCase);
        // Select the first built-in subshader. Later fallback subshaders may use fixed function passes.
        if (!sub.Success) return null;
        // A Category can wrap a SubShader. Do not drop inherited render state.
        var category = Regex.Match(source[..sub.Index], @"\bCategory\s*\{");
        if (category.Success && !string.IsNullOrWhiteSpace(source[(category.Index + category.Length)..sub.Index])) return null;
        var common = new List<string>();
        foreach (Match include in Regex.Matches(source[..sub.Index], @"\b(?:CGINCLUDE|HLSLINCLUDE)\b(.*?)\b(?:ENDCG|ENDHLSL)\b", RegexOptions.Singleline))
            common.Add(include.Groups[1].Value);
        var passes = new List<Pass>();
        string defaultName = "";
        var defaults = new Dictionary<string,string>();
        int pos = sub.Index + sub.Length;
        Match Next()
        {
            var token = ProgramToken.Match(source, pos);
            if (!token.Success) throw new NotSupportedException("Unknown ShaderLab syntax.");
            pos += token.Length;
            return token;
        }
        string Read() => Next().Value.Trim();
        void Expect(string value)
        {
            if (Read() != value) throw new InvalidDataException("Malformed ShaderLab pass.");
        }
        string Block()
        {
            int start = pos;
            Expect("{");
            while (Read() != "}") { }
            return source[start..pos];
        }
        bool Comma()
        {
            var m = ProgramToken.Match(source, pos);
            if (m.Groups["token"].Value != ",") return false;
            pos += m.Length;
            return true;
        }
        void Command(string command, Dictionary<string,string> state)
        {
            switch (command)
            {
                case "Stencil":
                    Expect("{");
                    for (string op = Read(); op != "}"; op = Read())
                    {
                        if (!Regex.IsMatch(op, @"^(?:Ref|ReadMask|WriteMask|(?:Comp|Pass|Fail|ZFail)(?:Front|Back)?)$"))
                            throw new NotSupportedException("Unknown stencil command.");
                        state[op] = Read();
                    }
                    break;
                case "Fog": Block(); break; // No fog variants in the preview.
                case "LOD": Read(); break;
                case "Lighting": Expect("Off"); break;
                case "Cull": case "ColorMask": case "ZTest": case "ZWrite": case "ZClip": case "AlphaToMask":
                    state[command] = Read();
                    break;
                case "Offset":
                    string factor = Read();
                    Expect(",");
                    state[command] = factor + " " + Read();
                    break;
                case "Blend": case "BlendOp":
                    string Pair() => command == "Blend" ? Read() + " " + Read() : Read();
                    string rgb = Read();
                    if (command == "Blend")
                    {
                        if (rgb == "Off") { state.Remove(command); break; }
                        rgb += " " + Read();
                    }
                    state[command] = rgb + ", " + (Comma() ? Pair() : rgb);
                    break;
                default: throw new NotSupportedException("Unknown ShaderLab command.");
            }
        }
        while (true)
        {
            var token = Next();
            if (token.Groups["block"].Success)
            {
                if (!token.Groups["block"].Value.EndsWith("INCLUDE") || passes.Count != 0) return null;
                common.Add(token.Groups["body"].Value);
                continue;
            }
            string key = token.Value.Trim();
            if (key == "}") break;
            if (key == "Name") { defaultName = Read().Trim('"').ToUpperInvariant(); continue; }
            if (key == "Tags")
            {
                tags = "Tags " + Block();
                if (Regex.IsMatch(tags, @"""RenderPipeline""\s*=\s*""[^""]+""", RegexOptions.IgnoreCase)) return null;
                continue;
            }
            if (key == "GrabPass")
            {
                Expect("{");
                string? texture = null;
                string grabTags = "";
                for (string part = Read(); part != "}"; part = Read())
                {
                    if (part == "Tags") grabTags = "Tags " + Block();
                    else if (texture == null && part.StartsWith('"')) texture = part.Trim('"');
                    else return null;
                }
                passes.Add(new Pass(texture ?? "", "GrabPass", State("", grabTags), grabTags));
                continue;
            }
            if (key != "Pass") { Command(key, defaults); continue; }
            Expect("{");
            var state = new Dictionary<string,string>(defaults);
            string name = defaultName, passTags = "";
            string? program = null;
            while (true)
            {
                var item = Next();
                if (item.Groups["block"].Success)
                {
                    var block = item.Groups["block"].Value;
                    if (program != null || !block.EndsWith("PROGRAM") ||
                        item.Groups["end"].Value != (block == "CGPROGRAM" ? "ENDCG" : "ENDHLSL")) return null;
                    program = string.Join("\n", common.Append(item.Groups["body"].Value));
                    continue;
                }
                string command = item.Value.Trim();
                if (command == "}") break;
                if (command == "Tags") passTags = "Tags " + Block();
                else if (command == "Name") name = Read().Trim('"').ToUpperInvariant();
                else Command(command, state);
            }
            string mode = Regex.Match(passTags, @"""LightMode""\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase).Groups[1].Value;
            if (mode is "Meta" or "SceneSelectionPass" or "ScenePickingPass" or "Picking") continue;
            if (mode == "") mode = "Always";
            if (mode is not ("Always" or "ForwardBase" or "ForwardAdd" or "ShadowCaster") || program == null) return null;
            var groups = Choices(program).ToArray();
            var fixedFeatures = features.Except(groups.SelectMany(g => g.Names)).ToArray();
            var hlsl = VertexFragment(ExpandIncludes(program, directory), fixedFeatures);
            if (hlsl == null) return null;
            string commands = string.Join("\n", state.Select(p => p.Key + " " + p.Value));
            bool baseLights = program.Contains("multi_compile_fwdbase");
            var declared = FeatureDirective.Matches(program)
                .SelectMany(m => m.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToHashSet();
            passes.Add(new Pass(name, mode, State(name, passTags + "\n" + commands), hlsl,
                VertexLights: baseLights || declared.Contains("VERTEXLIGHT_ON"),
                Shadows: baseLights || declared.Contains("SHADOWS_SCREEN") || program.Contains("multi_compile_fwdadd_fullshadows"),
                Groups: groups, Skip: Skipped(program)));
        }
        return passes.Any(p => p.Mode != "GrabPass") ? passes.ToArray() : null;
    }

    // Inline adjacent project headers so the downstream compiler needs no
    // access to the project. Their contents are part of the shader cache key.
    static string ExpandIncludes(string source, string directory)
    {
        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int remaining = 4 * 1024 * 1024;
        string Expand(string code) => Regex.Replace(code, @"(?m)^[ \t]*#[ \t]*include[^\r\n]*", directive =>
        {
            var m = Regex.Match(directive.Value, @"#[ \t]*include[ \t]*""([a-zA-Z0-9_-]+\.(?:cginc|hlsl))""\s*$");
            if (!m.Success) throw new NotSupportedException("Expected a simple shader include filename.");
            string name = m.Groups[1].Value;
            string path = Path.Combine(directory, name);
            var file = new FileInfo(path);
            if (!file.Exists)
            {
                if (Regex.IsMatch(name, @"^(?:Unity\w*|AutoLight|Lighting|HLSLSupport|TerrainEngine|Tessellation)\.cginc$"))
                    return directive.Value;
                throw new NotSupportedException("Unavailable shader header.");
            }
            if (active.Count >= 16 || !active.Add(name) || file.Length > remaining ||
                (file.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new NotSupportedException("Unsupported recursive, linked or oversized shader include.");
            remaining -= (int)file.Length;
            string body = Expand(Source(path));
            active.Remove(name);
            return "\n" + body + "\n";
        });
        return Expand(source);
    }

    static string? VertexFragment(string code, string[] features)
    {
        string Entry(string stage)
        {
            var m = Regex.Matches(code, @"(?m)^[ \t]*#\s*pragma\s+" + stage + @"\s+([a-zA-Z_]\w*)\s*$");
            return m.Count == 1 ? m[0].Groups[1].Value : "";
        }
        string vertex = Entry("vertex"), fragment = Entry("fragment");
        if (vertex == "" || fragment == "" || vertex == fragment) return null;
        // Compile the non-procedural particle variant. This preview does
        // not enable procedural GPU instancing.
        code = Regex.Replace(code, @"(?m)^[ \t]*#pragma[ \t]+instancing_options[ \t]+procedural:\w+[ \t]*\r?$", "");
        if (Regex.IsMatch(code, @"#\s*pragma\s+(?:geometry|hull|domain|surface|instancing_options|require)\b")) return null;
        var active = FeatureDirective.Matches(code).SelectMany(m => m.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Intersect(features, StringComparer.Ordinal);
        string defines = string.Concat(active.Select(k => "#define " + k + " 1\n"));
        if (vertex != "vert") defines += "#define " + vertex + " vert\n";
        if (fragment != "frag") defines += "#define " + fragment + " frag\n";
        return Headers + "\n" + defines + Regex.Replace(code, @"(?m)^[ \t]*#\s*pragma[^\r\n]*", "");
    }
}
