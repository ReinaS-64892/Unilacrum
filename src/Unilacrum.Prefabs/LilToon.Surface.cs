// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.RegularExpressions;
using V = Unilacrum.ComponentValue;

namespace Unilacrum.Prefabs;

internal sealed partial class LilToon
{
    // Source programs are executable content. Only
    // the caller's opt-in preview path may compile a project CGPROGRAM.
    readonly HashSet<string> unsupportedShaders = new(StringComparer.Ordinal);

    internal bool TryAuthoredMaterial(string id, V mat, string guid, Action<string>? diagnostic = null)
    {
        if (unsupportedShaders.Contains(guid)) return false;
        var file = resolve(guid);
        if (!materialSources.TryGetValue(guid, out var source))
        {
            if (!file.EndsWith(".shader", StringComparison.OrdinalIgnoreCase)) return false;
            materialSources.Add(guid, source = Source(file));
        }
        bool surface = Regex.IsMatch(source, @"#pragma\s+surface\b");
        string[] features = ProgramFeatures(source, mat);
        string key = "authored:" + guid + ":" + string.Join(" ", features);
        if (!shaders.TryGetValue(key, out var shader))
        {
            try
            {
                string? tags = null;
                var directory = Path.GetDirectoryName(file)!;
                var passes = surface ? SurfacePasses(source, directory, features) : ProgramPasses(source, directory, features, out tags);
                if (passes == null)
                {
                    diagnostic?.Invoke(surface ? "Unsupported surface program." : "Unsupported pass layout or program.");
                    unsupportedShaders.Add(guid);
                    return false;
                }
                shader = new Shader($"AvatarShader.{shaders.Count}", source, Properties(source).ToArray(), passes, TagSource: tags, AssetGuid: guid);
            }
            catch (Exception e) when (e is NotSupportedException or InvalidDataException or FormatException or OverflowException)
            {
                diagnostic?.Invoke(e.Message);
                unsupportedShaders.Add(guid);
                return false;
            }
            shaders.Add(key, shader);
        }
        AddMaterial(id, mat, shader);
        return true;
    }

    static Pass[]? SurfacePasses(string source, string directory, string[] features)
    {
        var sub = Regex.Match(source, @"\bSubShader\s*\{");
        if (!sub.Success || Regex.Matches(source, @"\bSubShader\s*\{").Count != 1) return null;
        var body = source[(sub.Index + sub.Length)..];
        var programs = Regex.Matches(body, @"\b(CGPROGRAM|CGINCLUDE)\b(.*?)\bENDCG\b", RegexOptions.Singleline);
        if (programs.Count == 0) return null;
        var state = body[..programs[0].Index];
        var grab = Regex.Match(state, @"\bGrabPass\s*\{\s*(?:""(\w+)"")?\s*\}");
        if (grab.Success) state = state.Remove(grab.Index, grab.Length);
        if (Regex.IsMatch(state, @"\b(?:Pass|GrabPass|UsePass|Stencil|ColorMask)\b")) return null;
        var surface = programs.Where(p => p.Groups[1].Value == "CGPROGRAM" &&
            Regex.IsMatch(p.Groups[2].Value, @"#pragma\s+surface\b")).ToArray();
        if (surface.Length != 1) return null;
        string code = string.Join("\n", programs.Where(p => p.Groups[1].Value == "CGINCLUDE")
            .Select(p => p.Groups[2].Value).Append(surface[0].Groups[2].Value));
        var directive = Regex.Match(code, @"(?m)^[ \t]*#pragma[ \t]+surface[ \t]+(\w+)[ \t]+(Unlit|Standard)\b([^\r\n]*)");
        if (!directive.Success) return null;
        bool standard = directive.Groups[2].Value == "Standard";
        if (!standard && !Regex.IsMatch(code, @"\bLightingUnlit\s*\(\s*SurfaceOutput\s+\w+\s*,\s*(?:half|fixed|float)3\s+\w+\s*,\s*(?:half|fixed|float)\s+\w+\s*\)"))
            return null;
        string vertex = "";
        bool fade = false, alpha = false, shadows = true, ambient = true, add = true, full = false, caster = false;
        foreach (string option in directive.Groups[3].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (option == "keepalpha") alpha = true;
            else if (option == "alpha:fade") fade = true;
            else if (Regex.IsMatch(option, @"^vertex:[a-zA-Z_]\w*$")) vertex = option[7..];
            else if (option == "noforwardadd") add = false;
            else if (option == "addshadow") caster = true;
            else if (option == "noshadow") shadows = false;
            else if (option == "noambient") ambient = false;
            else if (option == "fullforwardshadows") full = true;
            else if (option is not ("nofog" or "nometa" or "nolightmap"))
                return null;
        }
        if (caster && Regex.IsMatch(code, @"\b(?:clip|discard)\b")) return null;
        // Keep the accepted interface narrow. Unknown interpolators or
        // variants need their own generation rules.
        var input = Regex.Match(code, @"\bstruct\s+Input\s*\{([^{}]+)\}");
        var groups = Choices(code).ToArray();
        var defines = FeatureDefines(code, FixedFeatures(code, features, groups));
        var skip = Skipped(code);
        if (!input.Success || Regex.IsMatch(FeatureDirective.Replace(code, ""), @"(?m)^[ \t]*#pragma\s+(?!target\b|surface\b|skip_variants\b)")) return null;
        var varying = new List<string>();
        var send = new List<string>();
        var receive = new List<string>();
        var declarations = new List<string>();
        if (standard)
        {
            // Normal maps require tangent-space conversion, which this adapter does not generate.
            if (Regex.IsMatch(code, @"\.\s*Normal\b")) return null;
            varying.Add("float3 world : TEXCOORD0;");
            varying.Add("float3 normal : TEXCOORD1;");
            send.Add("o.world = mul(unity_ObjectToWorld, v.vertex).xyz;");
            send.Add("o.normal = UnityObjectToWorldNormal(v.normal);");
        }
        foreach (string field in input.Groups[1].Value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            int slot = varying.Count;
            if (slot >= 8) return null;
            var uv = Regex.Match(field, @"^(?:half|float)2\s+uv([234]?)(_\w+)$");
            var color = Regex.Match(field, @"^(?:fixed|half|float)4\s+(\w+)\s*:\s*COLOR0?$", RegexOptions.IgnoreCase);
            string name, value, type;
            if (uv.Success)
            {
                string index = uv.Groups[1].Value;
                string channel = index.Length == 0 ? "" : (int.Parse(index) - 1).ToString();
                string textureName = uv.Groups[2].Value;
                name = "uv" + index + textureName;
                value = $"TRANSFORM_TEX(v.texcoord{channel}, {textureName})";
                type = "float2";
                if (!Regex.IsMatch(code, @"\b(?:half|float|fixed)4\s+" + textureName + @"_ST\b"))
                    declarations.Add($"float4 {textureName}_ST;");
            }
            else if (color.Success)
            {
                name = color.Groups[1].Value;
                value = "v.color";
                type = "float4";
            }
            else if (Regex.IsMatch(field, @"^float4\s+screenPos$"))
            {
                name = "screenPos";
                value = "ComputeScreenPos(o.pos)";
                type = "float4";
            }
            else if (standard && Regex.IsMatch(field, @"^float3\s+worldNormal$"))
            {
                receive.Add("data.worldNormal = normalize(i.normal);");
                continue;
            }
            else if (standard && Regex.IsMatch(field, @"^float3\s+worldPos$"))
            {
                receive.Add("data.worldPos = i.world;");
                continue;
            }
            else if (Regex.IsMatch(field, @"^float3\s+worldPos$"))
            {
                name = "worldPos";
                value = "mul(unity_ObjectToWorld, v.vertex).xyz";
                type = "float3";
            }
            else return null;
            varying.Add($"{type} field{slot} : TEXCOORD{slot};");
            send.Add($"o.field{slot} = {value};");
            receive.Add($"data.{name} = i.field{slot};");
        }
        if (standard)
        {
            varying.Add("""
                UNITY_LIGHTING_COORDS(8,9)
                #ifdef VERTEXLIGHT_ON
                half3 vertexLight : TEXCOORD10;
                #endif
                """);
            send.Add("""
                UNITY_TRANSFER_LIGHTING(o, v.texcoord1.xy);
                #ifdef VERTEXLIGHT_ON
                o.vertexLight = Shade4PointLights(unity_4LightPosX0, unity_4LightPosY0, unity_4LightPosZ0,
                    unity_LightColor[0].rgb, unity_LightColor[1].rgb, unity_LightColor[2].rgb,
                    unity_LightColor[3].rgb, unity_4LightAtten0, o.world, normalize(o.normal));
                #endif
                """);
        }
        string modify = "";
        if (vertex.Length > 0)
        {
            if (!Regex.IsMatch(code, @"\bvoid\s+" + vertex + @"\s*\(\s*inout\s+appdata_full\s+\w+\s*,\s*out\s+Input\s+\w+\s*\)")) return null;
            modify = $"Input customInput; {vertex}(v, customInput);";
        }
        code = Regex.Replace(code, @"(?m)^[ \t]*#pragma[^\n]*", "");
        if (Regex.IsMatch(code, @"(?m)^[ \t]*#(?!(?:if|else|endif|define)\b|include[ \t]+""[\w./-]+\.(?:cginc|hlsl)""[ \t]*\r?$)")) return null;
        code = ExpandIncludes(code, directory);
        // D3DReflect needs a named sampler for each material texture.
        code = Regex.Replace(code, @"\b(?:uniform\s+)?sampler2D\s+(\w+)\s*;", "Texture2D $1; SamplerState sampler$1;");
        code = Regex.Replace(code, @"\btex2D\s*\(\s*(\w+)\s*,", "$1.Sample(sampler$1,");
        code = defines + code;
        string output = standard ? "SurfaceOutputStandard" : "SurfaceOutput";
        string lighting = standard ? $$"""
            UnityGI gi;
            UNITY_INITIALIZE_OUTPUT(UnityGI, gi);
            gi.light.dir = normalize(UnityWorldSpaceLightDir(i.world));
            UNITY_LIGHT_ATTENUATION(atten, i, i.world);
            gi.light.color = _LightColor0.rgb * atten;
            #ifdef UNITY_PASS_FORWARDBASE
            {{(ambient ? "gi.indirect.diffuse = max(ShadeSH9(half4(s.Normal, 1)), 0);" : "")}}
            #ifdef VERTEXLIGHT_ON
            gi.indirect.diffuse += i.vertexLight;
            #endif
            gi.indirect.diffuse *= s.Occlusion;
            #endif
            float4 result = LightingStandard(s, normalize(UnityWorldSpaceViewDir(i.world)), gi);
            """ : "float4 result = LightingUnlit(s, _WorldSpaceLightPos0.xyz, 1);";
        string program = $$"""
            #include "UnityCG.cginc"
            #include "Lighting.cginc"
            {{(standard ? "#include \"UnityPBSLighting.cginc\"\n#include \"AutoLight.cginc\"" : "")}}
            {{code}}
            {{string.Join("\n", declarations.Distinct())}}
            struct SurfaceVaryings {
                float4 pos : SV_POSITION;
                {{string.Join("\n", varying)}}
                UNITY_VERTEX_OUTPUT_STEREO
            };
            SurfaceVaryings vert(appdata_full v) {
                UNITY_SETUP_INSTANCE_ID(v);
                SurfaceVaryings o;
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                {{modify}}
                o.pos = UnityObjectToClipPos(v.vertex);
                {{string.Join("\n", send)}}
                return o;
            }
            float4 frag(SurfaceVaryings i) : SV_Target {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                Input data;
                {{string.Join("\n", receive)}}
                {{output}} s;
                UNITY_INITIALIZE_OUTPUT({{output}}, s);
                {{(standard ? "s.Normal = normalize(i.normal); s.Occlusion = 1;" : "s.Normal = float3(0,0,1);")}}
                {{directive.Groups[1].Value}}(data, s);
                {{lighting}}
                #ifdef UNITY_PASS_FORWARDBASE
                result.rgb += s.Emission;
                #endif
                result.a = {{(alpha || fade ? "s.Alpha" : "1")}};
                return result;
            }
            """;
        var commands = Regex.Matches(state, @"(?m)^[ \t]*(?:Blend|Cull|ZWrite|ZTest|Offset|AlphaToMask)[ \t]+[^\r\n]+")
            .Select(m => m.Value.Trim()).ToList();
        if (fade)
        {
            if (!commands.Any(c => c.StartsWith("Blend"))) commands.Add("Blend SrcAlpha OneMinusSrcAlpha");
            if (!commands.Any(c => c.StartsWith("ZWrite"))) commands.Add("ZWrite Off");
        }
        for (int i = 0; i < commands.Count; i++)
        {
            var blend = Regex.Match(commands[i], @"^Blend\s+(\S+\s+\S+)$");
            if (blend.Success) commands[i] += ", " + blend.Groups[1].Value;
        }
        string pass = "Tags { \"LightMode\"=\"ForwardBase\" }\n" + string.Join("\n", commands);
        var passes = new List<Pass>();
        if (grab.Success) passes.Add(new Pass(grab.Groups[1].Value, "GrabPass", State("", ""), ""));
        passes.Add(new Pass("FORWARD", "ForwardBase", State("FORWARD", pass), program,
            VertexLights: standard, Shadows: standard && shadows, Groups: groups, Skip: skip));
        if (standard && add)
        {
            commands.RemoveAll(c => c.StartsWith("Blend") || c.StartsWith("ZWrite"));
            commands.Add("ZWrite Off");
            commands.Add(fade ? "Blend SrcAlpha One, Zero One" : "Blend One One, Zero One");
            string delta = "Tags { \"LightMode\"=\"ForwardAdd\" }\n" + string.Join("\n", commands);
            passes.Add(new Pass("FORWARD_DELTA", "ForwardAdd", State("FORWARD_DELTA", delta), program,
                Shadows: shadows && full, Groups: groups, Skip: skip));
        }
        if (caster)
        {
            string shadow = $$"""
                #include "UnityCG.cginc"
                #include "Lighting.cginc"
                {{(standard ? "#include \"UnityPBSLighting.cginc\"" : "")}}
                {{code}}
                struct ShadowVaryings {
                    V2F_SHADOW_CASTER;
                    UNITY_VERTEX_OUTPUT_STEREO
                };
                ShadowVaryings vert(appdata_full v) {
                    UNITY_SETUP_INSTANCE_ID(v);
                    ShadowVaryings o;
                    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                    {{modify}}
                    TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                    return o;
                }
                float4 frag(ShadowVaryings i) : SV_Target {
                    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                    SHADOW_CASTER_FRAGMENT(i)
                }
                """;
            var cull = commands.FirstOrDefault(c => c.StartsWith("Cull"));
            string stateText = "Tags { \"LightMode\"=\"ShadowCaster\" }\nZWrite On\n" + cull;
            passes.Add(new Pass("ShadowCaster", "ShadowCaster", State("ShadowCaster", stateText), shadow,
                Groups: groups, Skip: skip));
        }
        return passes.ToArray();
    }
}
