// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Unilacrum.AssetBundle;

namespace Unilacrum.Prefabs;

internal sealed partial class ShaderLabCompiler
{
    // Compile once per SDK shader. The profile is transient and never written into the input project.
    internal void CompileMetal(AvatarProfile profile, string project, string builtins, string? checkout)
    {
        string? tools = null;
        string sdk = Path.Combine(project, "Packages", "com.vrchat.base", "Runtime", "VRCSDK", "Sample Assets", "Shaders", "Mobile");
        foreach (var asset in AndroidShader.Plan(scene.Roots.Single().Snapshots,
                     shaders.Keys.Where(key => key != AndroidShader.Diffuse.Key && key != AndroidShader.VertexLit.Key)).Values)
        {
            // The two legacy fallbacks share the SDK Diffuse program.
            var source = asset.File == null ? AndroidShader.MobileDiffuse : asset;
            if (!profile.MetalPrograms.TryGetValue(source.Key, out var stages))
            {
                string code = MetalSource(shaders[source.Key].Source, source, sdk);
                tools ??= MetalTools(checkout);
                stages = CompileMetalStages(code, Path.Combine(builtins, "Shaders", "CGIncludes"), tools);
                profile.MetalPrograms[source.Key] = stages;
            }
            profile.MetalPrograms[asset.Key] = stages;
        }
    }

    internal static string MetalSource(string shader, AndroidShader asset, string sdk)
    {
        if (asset != AndroidShader.MobileDiffuse && asset.File != "ToonLit")
            throw new NotSupportedException($"No iOS Metal support for {asset.Name}. Use VRChat/Mobile/Toon Lit or Diffuse.");
        var programs = Regex.Matches(shader, @"\bCGPROGRAM\b(.*?)\bENDCG\b", RegexOptions.Singleline);
        if (programs.Count != 1) throw new InvalidDataException("Expected one SDK CGPROGRAM.");
        string body = programs[0].Groups[1].Value;
        if (asset == AndroidShader.MobileDiffuse)
        {
            if (!Regex.IsMatch(body, @"#pragma\s+surface\s+surf\s+LambertVRC\b"))
                throw new InvalidDataException("Expected the SDK LambertVRC surface interface.");
            body = body.Replace("#include \"VRChat.cginc\"", Source(Path.Combine(sdk, "VRChat.cginc")));
            body += "\n" + LambertEntryPoints;
        }
        // Only the trusted built-in headers are available to project programs.
        if (body.Contains("\\\n") || body.Contains("\\\r") || body.Contains('\0'))
            throw new InvalidDataException("Unsupported SDK preprocessor continuation.");
        foreach (Match line in Regex.Matches(body, @"(?m)#\s*include[^\r\n]*"))
            if (!Regex.IsMatch(line.Value, "^#\\s*include\\s+\"(UnityCG|UnityPBSLighting|AutoLight)\\.cginc\"\\s*$"))
                throw new InvalidDataException("Unexpected include in SDK mobile shader.");
        return "#include \"HLSLSupport.cginc\"\n#include \"UnityShaderVariables.cginc\"\n" + body;
    }

    // glslang accepts HLSL entry points. Surface Shader's material and lighting functions
    // remain in the SDK. Supply the ForwardBase inputs expected by those functions.
    const string LambertEntryPoints = """
        float4 _MainTex_ST;
        struct Varyings {
            float4 pos : SV_POSITION;
            float2 uv : TEXCOORD0;
            float3 normal : TEXCOORD1;
            float4 color : COLOR;
            float3 world : TEXCOORD2;
        };
        struct Attributes {
            float4 vertex : POSITION;
            float3 normal : NORMAL;
            float4 color : COLOR;
            float2 texcoord : TEXCOORD0;
        };
        Varyings vert(Attributes v) {
            Varyings o;
            o.pos = UnityObjectToClipPos(v.vertex);
            o.uv = TRANSFORM_TEX(v.texcoord, _MainTex);
            o.normal = UnityObjectToWorldNormal(v.normal);
            o.color = v.color;
            o.world = mul(unity_ObjectToWorld, v.vertex).xyz;
            return o;
        }
        float4 frag(Varyings i):SV_Target {
            Input input = (Input)0;
            input.uv_MainTex = i.uv;
            input.color = i.color;
            SurfaceOutputVRC s = (SurfaceOutputVRC)0;
            s.Normal = normalize(i.normal);
            surf(input, s);
            UnityGIInput data = (UnityGIInput)0;
            data.worldPos = i.world;
            data.light.dir = UnityWorldSpaceLightDir(i.world);
            data.light.color = _LightColor0.rgb;
            data.atten = 1;
            data.ambient = ShadeSH9(float4(s.Normal, 1));
            UnityGI gi = (UnityGI)0;
            LightingLambertVRC_GI(s, data, gi);
            return LightingLambertVRC(s, gi);
        }
        """;

    // The shader project and current working directory never select a compiler.
    static string MetalTools(string? checkout)
    {
        string packaged = Path.Combine(AppContext.BaseDirectory, "metal");
        if (Directory.Exists(packaged) || checkout == null) return packaged;
        string native = Path.Combine(Path.GetFullPath(checkout), "native", "metal");
        if (!File.Exists(Path.Combine(native, "build.sh")))
            throw new DirectoryNotFoundException($"Missing Metal tools in {native}. Initialize Unilacrum/native/metal submodules.");
        var start = new ProcessStartInfo("bash", "build.sh") {
            WorkingDirectory = native, RedirectStandardOutput = true, UseShellExecute = false
        };
        using var build = Process.Start(start) ?? throw new IOException("Cannot start the Metal tools build.");
        build.StandardOutput.ReadToEnd();
        build.WaitForExit();
        if (build.ExitCode != 0) throw new IOException($"Metal tools build failed. Check {native}/build.sh.");
        return Path.Combine(native, "bin", "host");
    }

    internal static MetalStage[] CompileMetalStages(string source, string includes, string tools)
    {
        var folder = Directory.CreateTempSubdirectory("ulac-metal-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "pass.hlsl"), source);
            return [Compile("vert"), Compile("frag")];
        }
        finally { folder.Delete(true); }

        MetalStage Compile(string stage)
        {
            bool vertex = stage == "vert";
            Run("glslang", "-D", "-V", "-Os", "--auto-map-bindings", "--auto-map-locations",
                "-S", stage, "-e", "xlatMtlMain", "--source-entrypoint", stage,
                "-DSHADER_API_METAL=1", "-DSHADER_API_MOBILE=1", "-DSHADER_TARGET=30", "-DUNITY_VERSION=600000",
                "-Dsampler2D_float=sampler2D", "-Dsampler2D_half=sampler2D", "-DTexture2D_half=Texture2D",
                "-DTexture2D_float=Texture2D", "-DUNITY_PASS_FORWARDBASE=1", "-DDIRECTIONAL=1",
                "-DUNITY_BRDF_PBS=BRDF2_Unity_PBS", vertex ? "-DSHADER_STAGE_VERTEX=1" : "-DSHADER_STAGE_FRAGMENT=1",
                "-I" + Path.GetFullPath(includes), "pass.hlsl", "-o", "pass.spv");
            Run("spirv-opt", "--eliminate-dead-members", "pass.spv", "-o", "active.spv");
            string msl = Run("spirv-cross", "active.spv", "--msl", "--msl-ios", "--msl-version", "20100");
            using var json = JsonDocument.Parse(Run("spirv-cross", "active.spv", "--reflect"));
            return MetalBindings(json.RootElement, msl, vertex);
        }

        string Run(string tool, params string[] arguments)
        {
            string binary = Path.Combine(tools, OperatingSystem.IsWindows() ? tool + ".exe" : tool);
            if (!Path.IsPathFullyQualified(binary) || !File.Exists(binary))
                throw new FileNotFoundException($"Missing bundled Metal compiler {binary}.", binary);
            var start = new ProcessStartInfo(binary) {
                WorkingDirectory = folder.FullName, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (string argument in arguments) start.ArgumentList.Add(argument);
            using var process = new Process { StartInfo = start };
            try { process.Start(); }
            catch (System.ComponentModel.Win32Exception e)
            {
                throw new IOException($"Cannot run bundled Metal tool {binary}.", e);
            }
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(60000))
            {
                process.Kill(true);
                process.WaitForExit();
                throw new TimeoutException($"{tool} timed out compiling iOS shader.");
            }
            if (process.ExitCode != 0)
                throw new InvalidDataException($"{tool} failed compiling iOS shader. {error.Result} {output.Result}");
            return output.Result;
        }
    }

    static MetalStage MetalBindings(JsonElement reflection, string msl, bool vertex)
    {
        string Name(JsonElement item) => item.GetProperty("name").GetString()!;
        JsonElement[] Items(string name) => reflection.TryGetProperty(name, out var list) ? list.EnumerateArray().ToArray() : [];
        var buffers = new List<MetalStage.Buffer>();
        foreach (var block in Items("ubos"))
        {
            string type = Name(block).Replace('$', '_');
            // SPIRV-Cross renumbers Metal buffer slots independently of Vulkan descriptor bindings.
            var match = Regex.Match(msl, @"\bconstant\s+" + Regex.Escape(type) + @"\s*&\s*\w+\s*\[\[buffer\((\d+)\)\]\]");
            if (!match.Success) throw new InvalidDataException($"Missing Metal buffer {type}.");
            var layout = reflection.GetProperty("types").GetProperty(block.GetProperty("type").GetString()!);
            buffers.Add(new MetalStage.Buffer {
                Name = (vertex ? "V" : "F") + (type == "_Global" ? "Globals" : type),
                Slot = int.Parse(match.Groups[1].Value),
                Size = block.GetProperty("block_size").GetInt32(),
                Fields = layout.GetProperty("members").EnumerateArray().Select(member =>
                {
                    string? kind = member.GetProperty("type").GetString();
                    if (kind is not ("vec4" or "mat4") || member.TryGetProperty("array", out _))
                        throw new NotSupportedException($"Unsupported Metal field {Name(member)} of type {kind}.");
                    return (Name(member), member.GetProperty("offset").GetInt32(), kind == "mat4");
                }).ToArray()
            });
        }
        if (buffers.Select(b => b.Slot).Distinct().Count() != buffers.Count ||
            Items("separate_images").Select(Name).SingleOrDefault() != (vertex ? null : "_MainTex") ||
            Items("separate_samplers").Select(Name).SingleOrDefault() != (vertex ? null : "sampler_MainTex") ||
            (!vertex && (!msl.Contains("[[texture(0)]]") || !msl.Contains("[[sampler(0)]]"))) ||
            !msl.Contains("xlatMtlMain("))
            throw new InvalidDataException("Unexpected SDK Metal resource layout.");
        int[] channels = vertex ? Items("inputs").OrderBy(i => i.GetProperty("location").GetInt32()).Select((input, i) =>
        {
            if (input.GetProperty("location").GetInt32() != i) throw new InvalidDataException("Sparse Metal vertex inputs.");
            return Name(input) switch {
                "v.vertex" => 0, "v.normal" => 1, "v.color" => 3, "v.texcoord" or "v.uv" => 4,
                _ => throw new NotSupportedException($"Unsupported Metal attribute {Name(input)}.")
            };
        }).ToArray() : [];
        return new MetalStage { Source = msl, Channels = channels, Buffers = buffers.OrderBy(b => b.Slot).ToArray() };
    }
}
