// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.RegularExpressions;
using V = Unilacrum.ComponentValue;

namespace Unilacrum.Prefabs;

internal sealed partial class ShaderLabCompiler
{
    // Work on ShaderLab tokens only. Keep program bodies opaque, including
    // HLSL braces, preprocessor branches and names that resemble pass commands.
    static readonly Regex ProgramToken = new("""
        \G\s*(?:(?<block>CGPROGRAM|CGINCLUDE|HLSLPROGRAM|HLSLINCLUDE)\b(?<body>.*?)\b(?<end>ENDCG|ENDHLSL)\b|(?<text>"[^"]*")|(?<token>\[[\w.]+\]|[\w.+-]+|[{},=]))
        """, RegexOptions.Singleline | RegexOptions.CultureInvariant);

    static readonly Regex FeatureDirective = new(
        @"(?m)^[ \t]*#\s*pragma[ \t]+(?<kind>shader_feature|multi_compile|dynamic_branch)(?<local>_local)?(?:_vertex|_fragment|_geometry|_hull|_domain)?[ \t]+([^\r\n]+)");

    static string[] ProgramFeatures(string source, V mat)
    {
        var saved = mat.Values("m_ValidKeywords").SingleOrDefault()?.Items.Select(i => i.Scalar)
            ?? mat.Values("m_ShaderKeywords").SingleOrDefault()?.Scalar.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            ?? [];
        // A referenced pass may declare additional keywords. Keep saved
        // names in the cache key. FeatureDefines and AddMaterial still filter
        // against declarations on the actual passes.
        if (Regex.IsMatch(source, @"\bUsePass\s+"""))
            return saved.Where(k => Regex.IsMatch(k, @"^[A-Za-z_]\w*$") && !k.All(c => c == '_'))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        return FeatureDirective.Matches(source).SelectMany(m => m.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(k => Regex.IsMatch(k, @"^[A-Za-z_]\w*$") && k is not ("_" or "__"))
            .Intersect(saved, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }

    readonly Dictionary<string, Dictionary<string, string?>> passLibrariesByDirectory = new(StringComparer.Ordinal);

    string PassLibrary(string directory, string shaderName)
    {
        // UsePass names are ShaderLab identifiers, never filesystem paths.
        if (!passLibrariesByDirectory.TryGetValue(directory, out var paths))
        {
            paths = new(StringComparer.Ordinal);
            long budget = 32 * 1024 * 1024;
            int count = 0;
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*.shader"))
            {
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (++count > 512 || (budget -= file.Length) < 0)
                    throw new NotSupportedException("Shader directory exceeds UsePass index limits.");
                string name = Quoted(Source(file.FullName), "Shader");
                if (name != "" && !paths.TryAdd(name, file.FullName)) paths[name] = null;
            }
            passLibrariesByDirectory.Add(directory, paths);
        }
        if (!paths.TryGetValue(shaderName, out string? path) || path == null)
            throw new NotSupportedException("Missing or ambiguous local UsePass shader.");
        return path;
    }

    Pass[]? ProgramPasses(string source, string directory, string[] features, out string? tags,
        string? selectedPass = null)
    {
        bool staged = IsPackageDirectory(directory);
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
                        if (rgb.Equals("Off", StringComparison.OrdinalIgnoreCase)) { state.Remove(command); break; }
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
                if (selectedPass != null) continue;
                passes.Add(new Pass(texture ?? "", "GrabPass", State("", grabTags), grabTags));
                continue;
            }
            if (key == "UsePass")
            {
                // Imported baking passes are not part of the avatar player.
                string target = Read().Trim('"');
                if (target.EndsWith("/META", StringComparison.OrdinalIgnoreCase)) continue;
                if (selectedPass != null) continue; // Only directly declared passes are eligible.
                int split = target.LastIndexOf('/');
                if (split <= 0 || split == target.Length - 1) return null;
                string library = PassLibrary(directory, target[..split]);
                var matches = ProgramPasses(Source(library), directory, features, out _, target[(split + 1)..].ToUpperInvariant());
                if (matches?.Length != 1) throw new NotSupportedException("Missing or ambiguous named pass in UsePass shader.");
                // Preserve the package library GUID and the union of texture
                // slots across its consumers when the .meta file is present.
                passes.Add(staged ? matches[0] with { Dependency = Path.GetFileNameWithoutExtension(library) } : matches[0]);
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
                    program = item.Groups["body"].Value;
                    continue;
                }
                string command = item.Value.Trim();
                if (command == "}") break;
                if (command == "Tags") passTags = "Tags " + Block();
                else if (command == "Name") name = Read().Trim('"').ToUpperInvariant();
                else Command(command, state);
            }
            if (selectedPass != null && name != selectedPass) continue;
            string mode = Regex.Match(passTags, @"""LightMode""\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase).Groups[1].Value;
            if (mode is "Never" or "Meta" or "SceneSelectionPass" or "ScenePickingPass" or "Picking") continue;
            if (mode == "") mode = "Always";
            if (mode is not ("Always" or "ForwardBase" or "ForwardAdd" or "ShadowCaster") || program == null) return null;
            string body = program;
            program = string.Join("\n", common.Append(body));
            var skipped = Skipped(program);
            // A mobile shader may explicitly strip both shadow caster variants.
            if (mode == "ShadowCaster" && skipped.Contains("SHADOWS_DEPTH") && skipped.Contains("SHADOWS_CUBE")) continue;
            var groups = staged ? LilToonChoices(program) : Choices(program, skipped).ToArray();
            var fixedFeatures = FixedFeatures(program, features, groups, skipped);
            var hlsl = VertexFragment(staged ? program : ExpandIncludes(program, directory),
                fixedFeatures, out bool geometry, out bool tessellation, staged ? (string.Join("\n", common), body) : null);
            if (hlsl == null) return null;
            string commands = string.Join("\n", state.Select(p => p.Key + " " + p.Value));
            bool baseLights = program.Contains("multi_compile_fwdbase");
            var declared = FeatureDirective.Matches(program)
                .SelectMany(m => m.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToHashSet();
            passes.Add(new Pass(name, mode, State(name, passTags + "\n" + commands), hlsl, Geometry: geometry, Tessellation: tessellation,
                VertexLights: staged ? program.Contains("LIL_OPTIMIZE_USE_VERTEXLIGHT")
                    : baseLights || declared.Contains("VERTEXLIGHT_ON"),
                Shadows: baseLights || declared.Contains("SHADOWS_SCREEN") || program.Contains("multi_compile_fwdadd_fullshadows"),
                Groups: groups, Skip: skipped));
        }
        return passes.Any(p => p.Mode != "GrabPass") ? passes.ToArray() : null;
    }

    // Inline project headers below the shader directory so the downstream compiler needs no
    // access to the project. Their contents are part of the shader cache key.
    static string ExpandIncludes(string source, string directory)
    {
        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int remaining = 4 * 1024 * 1024;
        string Expand(string code, string folder) => Regex.Replace(code, @"(?m)^[ \t]*#[ \t]*include[^\r\n]*", directive =>
        {
            var m = Regex.Match(directive.Value, @"#[ \t]*include[ \t]*""((?:\./)?(?:[\w.-]+/)*[\w.-]+\.(?:cginc|hlsl))""\s*$");
            if (!m.Success) throw new NotSupportedException("Expected a relative shader include filename.");
            string name = m.Groups[1].Value;
            // A shared include can also target SRPs in inactive branches. Leave
            // the branch decision to the preprocessor without opening packages.
            if (name.StartsWith("Packages/com.unity.render-pipelines.", StringComparison.Ordinal))
                return "#error Scriptable render pipeline headers require an SRP shader";
            string path = folder;
            var parts = name.Split('/');
            for (int i = 0; i < parts.Length - 1; i++)
            {
                if (i == 0 && parts[i] == ".") continue;
                if (parts[i] is "." or ".." || parts[i].EndsWith('.'))
                    throw new NotSupportedException("Unsupported shader include directory.");
                path = Path.Combine(path, parts[i]);
                var child = new DirectoryInfo(path);
                if (!child.Exists || (child.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new NotSupportedException("Missing or linked shader include directory.");
            }
            path = Path.Combine(path, parts[^1]);
            var file = new FileInfo(path);
            if (!file.Exists)
            {
                if (Regex.IsMatch(name, @"^(?:Unity\w*|AutoLight|Lighting|HLSLSupport|TerrainEngine|Tessellation)\.cginc$"))
                    return directive.Value;
                throw new NotSupportedException("Unavailable shader header.");
            }
            if (active.Count >= 16 || !active.Add(path) || file.Length > remaining ||
                (file.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new NotSupportedException("Unsupported recursive, linked or oversized shader include.");
            remaining -= (int)file.Length;
            string body = Expand(Source(path), Path.GetDirectoryName(path)!);
            active.Remove(path);
            return "\n" + body + "\n";
        });
        return Expand(source, directory);
    }

    static string[] FixedFeatures(string program, string[] features, Choice[] groups, string[] skipped)
    {
        var expanded = groups.SelectMany(g => g.Names).Concat(Builtins).ToHashSet(StringComparer.Ordinal);
        var selected = features.Except(expanded).Except(skipped).ToHashSet(StringComparer.Ordinal);
        // A required choice outside the variant budget still needs one keyword.
        // Preserve the first remaining alternative when the material has no saved selection.
        foreach (Match match in FeatureDirective.Matches(program))
        {
            if (match.Groups["kind"].Value == "dynamic_branch") continue;
            var names = match.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (names.Length == 0 || (names.Length == 1 && match.Groups["kind"].Value == "shader_feature")) continue;
            if (names.Any(n => n.All(c => c == '_') || expanded.Contains(n) || selected.Contains(n) ||
                !Regex.IsMatch(n, @"^[a-zA-Z_]\w*$"))) continue;
            if (names.FirstOrDefault(n => !skipped.Contains(n)) is { } first) selected.Add(first);
        }
        return selected.ToArray();
    }

    static string FeatureDefines(string code, string[] features)
    {
        var declarations = FeatureDirective.Matches(code);
        IEnumerable<string> Names(bool branch) => declarations
            .Where(m => (m.Groups["kind"].Value == "dynamic_branch") == branch)
            .SelectMany(m => m.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Distinct(StringComparer.Ordinal);
        var defines = new System.Text.StringBuilder();
        foreach (string name in Names(false).Intersect(features, StringComparer.Ordinal))
            defines.Append("#define ").Append(name).Append(" 1\n");
        // Specialize dynamic_branch booleans on the saved material keywords.
        foreach (string name in Names(true))
        {
            if (name.All(c => c == '_')) continue;
            if (!Regex.IsMatch(name, @"^[a-zA-Z_]\w*$"))
                throw new NotSupportedException("Invalid dynamic branch keyword.");
            defines.Append("static const bool ").Append(name).Append(features.Contains(name) ? " = true;\n" : " = false;\n");
        }
        return defines.ToString();
    }

    static string? VertexFragment(string code, string[] features, out bool geometry, out bool tessellation,
        (string Shared, string Body)? staged = null)
    {
        string Entry(string stage)
        {
            var m = Regex.Matches(code, @"(?m)^[ \t]*#\s*pragma\s+" + stage + @"\s+([a-zA-Z_]\w*)\s*$");
            return m.Count == 1 ? m[0].Groups[1].Value : "";
        }
        geometry = Regex.IsMatch(code, @"(?m)^[ \t]*#\s*pragma\s+geometry\b");
        string vertex = Entry("vertex"), fragment = Entry("fragment"), stream = Entry("geometry");
        tessellation = Regex.IsMatch(code, @"(?m)^[ \t]*#\s*pragma\s+(?:hull|domain)\b");
        string hull = Entry("hull"), domain = Entry("domain");
        if (tessellation && (hull == "" || domain == ""))
            throw new NotSupportedException("Tessellation requires one hull and one domain entry point.");
        var entries = new List<string> { vertex, fragment };
        if (geometry) entries.Add(stream);
        if (tessellation) entries.AddRange([hull, domain]);
        if (entries.Contains("") || entries.Distinct().Count() != entries.Count) return null;
        bool allowGeometry = geometry || staged != null, allowTessellation = tessellation;
        code = Regex.Replace(code, @"(?m)^[ \t]*#\s*pragma[ \t]+require[ \t]+([^\r\n]+)", m =>
            m.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).All(feature => feature switch
            {
                "geometry" => allowGeometry,
                "tesshw" or "tessellation" => allowTessellation,
                _ => false
            }) ? "" : m.Value);
        // Compile the non-procedural particle variant. This preview does
        // not enable procedural GPU instancing.
        code = Regex.Replace(code, @"(?m)^[ \t]*#pragma[ \t]+instancing_options[ \t]+procedural:\w+[ \t]*\r?$", "");
        if (Regex.IsMatch(code, @"#\s*pragma\s+(?:surface|instancing_options|require)\b")) return null;
        // The native driver reads entry-point aliases directly after Headers.
        string defines = "";
        if (vertex != "vert") defines += "#define " + vertex + " vert\n";
        if (fragment != "frag") defines += "#define " + fragment + " frag\n";
        if (tessellation && hull != "hull") defines += "#define " + hull + " hull\n";
        if (tessellation && domain != "domain") defines += "#define " + domain + " domain\n";
        if (geometry && stream != "geom")
        {
            // The geometry stage has a fixed entry in the native driver. Only
            // alias a custom name if it won't shadow an existing identifier.
            if (Regex.IsMatch(code, @"\bgeom\b")) return null;
            defines += "#define " + stream + " geom\n";
        }
        if (staged is {} parts)
            return PackageProgram(parts, defines, FeatureDefines(code, features));
        return Headers + "\n" + defines + FeatureDefines(code, features) + Regex.Replace(code, @"(?m)^[ \t]*#\s*pragma[^\r\n]*", "");
    }
}
