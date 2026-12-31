// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum;
using Unilacrum.Prefabs;
using Xunit;
using static Unilacrum.ComponentValue;

public sealed partial class AvatarPrefabTests
{
    [Fact]
    public void UnlitSurfaceUsesVertexHookAndAuthoredInputsInAllStereoModes()
    {
        string folder = Directory.CreateDirectory(Path.Combine(assets, "Shader")).FullName;
        Directory.CreateDirectory(Path.Combine(folder, "Includes"));
        File.WriteAllText(Path.Combine(assets, "LICENSE"), "fixture");
        string file = Path.Combine(assets, "test.shader");
        const string source = """
            Shader "Examples/Wave" {
            Properties {
                _Wave ("Wave", 2D) = "white" {}
                _Gain ("Gain", Range(0,8)) = 2
            }
            SubShader {
                Tags { "Queue"="Transparent" }
                Blend SrcAlpha OneMinusSrcAlpha
                Cull Off
                CGINCLUDE
                struct Input { float2 uv_Wave; float3 worldPos; float4 tint : COLOR; };
                sampler2D _Wave;
                #include "./Shader/Includes/Gain.cginc"
                #pragma dynamic_branch _ APPLY_GAIN
                void Bend(inout appdata_full v, out Input o) {
                    UNITY_INITIALIZE_OUTPUT(Input,o);
                    v.vertex.x += sin(_Time.y + v.vertex.y);
                }
                half4 LightingUnlit(SurfaceOutput s, half3 dir, half attenuation) { return 0; }
                void Paint(Input i, inout SurfaceOutput s) {
                    s.Emission = tex2D(_Wave,i.uv_Wave).rgb * i.tint.rgb * _Gain;
                    s.Alpha = saturate(i.worldPos.y);
                }
                ENDCG
                CGPROGRAM
                #pragma surface Paint Unlit vertex:Bend keepalpha
                ENDCG
            }}
            """;
        File.WriteAllText(Path.Combine(folder, "Includes", "Gain.cginc"), "float _Gain;");
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Model");
        var mat = Mapping(("m_Name", Text("Effect")), ("m_SavedProperties", Mapping()));
        var importer = new ShaderLabCompiler(scene, folder, _ => file, _ => throw new Exception(), (dir, count) =>
        {
            Assert.Equal(3, count);
            for (int i = 0; i < count; i++)
            {
                var job = File.ReadAllText(Path.Combine(dir, i + ".hlsl"));
                Assert.Contains("float _Gain;", job);
                Assert.Contains("static const bool APPLY_GAIN = false;", job);
                Assert.Contains("Bend(v, customInput)", job);
                Assert.Contains("Paint(data, s)", job);
                Assert.Contains("result.rgb += s.Emission", job);
                Assert.Contains("_Wave.Sample(sampler_Wave,", job);
                Assert.Contains("mul(unity_ObjectToWorld, v.vertex)", job);
                Assert.Contains("UNITY_VERTEX_OUTPUT_STEREO", job);
                Assert.DoesNotContain("#pragma surface", job);
                foreach (string stage in new[] { ".vert", ".frag" })
                {
                    var path = Path.Combine(dir, i + stage);
                    File.WriteAllText(path, "");
                    File.WriteAllBytes(path + ".dxbc", "DXBC"u8.ToArray());
                }
            }
        });
        File.WriteAllText(file, source.Replace("float3 worldPos", "float3 unknown"));
        Assert.False(importer.TryAuthoredMaterial("skip", mat, "unsupported"));
        File.WriteAllText(file, source.Replace("#pragma surface", "#include \"../outside.cginc\"\n#pragma surface"));
        Assert.False(importer.TryAuthoredMaterial("skip", mat, "include"));
        File.WriteAllText(file, source);
        const string guid = "12345678aabbccddeeff00112233ffab";
        Assert.True(importer.TryAuthoredMaterial("one", mat, guid));
        Assert.True(importer.TryAuthoredMaterial("two", mat, guid));
        importer.Build();
        var shader = Assert.Single(root.Snapshots.Values, s => s.TypeName == "Shader");
        Assert.Equal(new ulong[] { 0x87654321, 0xddccbbaa, 0x1100ffee, 0xbaff3322 },
            shader["m_AssetGUID"].Children.Select(f => f.GetValue<ulong>()));
        var pass = Assert.Single(shader["passes"].Children);
        var blend = pass["m_State"]["rtBlend0"];
        Assert.Equal(5f, blend["srcBlend"]["val"].GetValue<float>());
        Assert.Equal(10f, blend["destBlendAlpha"]["val"].GetValue<float>());
    }

    [Theory]
    [InlineData("", "", 12, 15)]
    [InlineData("_SceneCopy", "fullforwardshadows", 12, 27)]
    [InlineData("", "noshadow noambient noforwardadd", 6, 0)]
    public void StandardSurfaceCapturesScreenBeforeForwardPass(string name, string options, int bases, int adds)
    {
        string folder = Directory.CreateDirectory(Path.Combine(assets, "Shader")).FullName;
        Directory.CreateDirectory(Path.Combine(folder, "Includes"));
        File.WriteAllText(Path.Combine(assets, "LICENSE"), "fixture");
        string file = Path.Combine(assets, "glass.shader");
        string texture = name == "" ? "_GrabTexture" : name;
        File.WriteAllText(file, $$"""
            Shader "Examples/Glass" {
            Properties {}
            SubShader {
                Tags { "Queue"="Transparent" }
                GrabPass { {{(name == "" ? "" : "\"" + name + "\"")}} }
                Blend SrcAlpha OneMinusSrcAlpha
                CGPROGRAM
                #pragma surface Paint Standard keepalpha {{options}}
                UNITY_DECLARE_SCREENSPACE_TEXTURE({{texture}});
                struct Input { float4 screenPos; float3 worldPos; float3 worldNormal; };
                void Paint(Input i, inout SurfaceOutputStandard s) {
                    s.Emission = UNITY_SAMPLE_SCREENSPACE_TEXTURE({{texture}}, i.screenPos.xy / i.screenPos.w).rgb;
                    s.Alpha = saturate(dot(normalize(i.worldPos), i.worldNormal));
                }
                ENDCG
            }
            }
            """);
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Model");
        var importer = new ShaderLabCompiler(scene, folder, _ => file, _ => throw new Exception(), (dir, count) =>
        {
            Assert.Equal(bases + adds, count);
            for (int i = 0; i < count; i++)
            {
                var job = File.ReadAllText(Path.Combine(dir, i + ".hlsl"));
                Assert.Contains("ComputeScreenPos(o.pos)", job);
                Assert.Contains("LightingStandard(s,", job);
                Assert.Contains("UNITY_LIGHT_ATTENUATION(atten, i, i.world)", job);
                Assert.Contains("Shade4PointLights", job);
                Assert.Equal(!options.Contains("noambient"), job.Contains("ShadeSH9"));
                Assert.Equal(i >= bases, job.Contains("#define UNITY_PASS_FORWARDADD"));
                Assert.Contains("result.a = s.Alpha", job);
                foreach (string stage in new[] { ".vert", ".frag" })
                {
                    var path = Path.Combine(dir, i + stage);
                    File.WriteAllText(path, stage == ".vert" ? "" : $"texture {texture} 0 4\nsampler {texture} 1\n");
                    File.WriteAllBytes(path + ".dxbc", "DXBC"u8.ToArray());
                }
            }
        });
        var mat = Mapping(("m_Name", Text("Glass")), ("m_SavedProperties", Mapping()));
        Assert.True(importer.TryAuthoredMaterial("glass", mat, "source"));
        importer.Build();
        var shader = Assert.Single(root.Snapshots.Values, s => s.TypeName == "Shader");
        var passes = shader["passes"].Children;
        Assert.Equal(adds == 0 ? 2 : 3, passes.Count);
        var names = shader["m_KeywordNames"].Children.Select(k => k.GetValue<string>()).ToArray();
        string[] Variants(int index) => passes[index]["Fragment"]["variants"].Children.Select(v =>
            string.Join(" ", v["keywords"].Children.Select(k => names[k.GetValue<long>()]).Order())).ToArray();
        var main = Variants(1);
        Assert.Equal(bases, main.Distinct().Count());
        Assert.Equal(bases == 12, main.Contains("DIRECTIONAL SHADOWS_SCREEN VERTEXLIGHT_ON"));
        if (adds != 0)
        {
            var delta = Variants(2);
            Assert.Equal(adds, delta.Distinct().Count());
            Assert.Contains("POINT", delta);
            Assert.Contains("DIRECTIONAL_COOKIE", delta);
            Assert.Contains("POINT_COOKIE STEREO_INSTANCING_ON", delta);
            Assert.Equal(adds == 27, delta.Contains("SHADOWS_DEPTH SPOT"));
            Assert.Equal(adds == 27, delta.Contains("POINT SHADOWS_CUBE"));
            Assert.Equal(0f, passes[2]["m_State"]["zWrite"]["val"].GetValue<float>());
            Assert.Equal(1f, passes[2]["m_State"]["rtBlend0"]["destBlend"]["val"].GetValue<float>());
        }
        Assert.Equal(2, passes[0]["m_Type"].GetValue<long>());
        Assert.Equal(name, passes[0]["m_TextureName"].GetValue<string>());
        var binding = Assert.Single(passes[1]["Fragment"]["textures"].Children);
        Assert.Equal(1, binding["sampler"].GetValue<long>());
    }

    [Fact]
    public void SurfaceKeywordsRespectExclusiveChoicesSkipsAndSavedSpecialization()
    {
        string folder = Directory.CreateDirectory(Path.Combine(assets, "Shader")).FullName;
        Directory.CreateDirectory(Path.Combine(folder, "Includes"));
        File.WriteAllText(Path.Combine(assets, "LICENSE"), "fixture");
        string file = Path.Combine(assets, "caster.shader");
        File.WriteAllText(file, """
            Shader "Examples/Caster" {
            Properties {}
            SubShader {
                Cull Off
                CGPROGRAM
                #pragma surface Paint Standard addshadow noforwardadd
                #pragma multi_compile __ RED BLUE
                #pragma shader_feature_local_fragment SAVED
                #pragma skip_variants VERTEXLIGHT_ON
                struct Input { float3 worldPos; };
                void Paint(Input i, inout SurfaceOutputStandard s) { s.Albedo = i.worldPos; }
                ENDCG
            }
            }
            """);
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Model");
        var importer = new ShaderLabCompiler(scene, folder, _ => file, _ => throw new Exception(), (dir, count) =>
        {
            Assert.Equal(36, count);
            int casters = 0;
            for (int i = 0; i < count; i++)
            {
                var job = File.ReadAllText(Path.Combine(dir, i + ".hlsl"));
                Assert.DoesNotContain("#define VERTEXLIGHT_ON", job);
                Assert.DoesNotContain("#define __ ", job);
                Assert.False(job.Contains("#define RED") && job.Contains("#define BLUE"));
                Assert.Contains("#define SAVED 1", job);
                if (job.Contains("SHADOW_CASTER_FRAGMENT(i)")) casters++;
                foreach (string stage in new[] { ".vert", ".frag" })
                {
                    var path = Path.Combine(dir, i + stage);
                    File.WriteAllText(path, "");
                    File.WriteAllBytes(path + ".dxbc", "DXBC"u8.ToArray());
                }
            }
            Assert.Equal(18, casters);
        });
        var mat = Mapping(("m_Name", Text("Caster")), ("m_SavedProperties", Mapping()),
            ("m_ShaderKeywords", Text("BLUE SAVED OTHER")));
        Assert.True(importer.TryAuthoredMaterial("lit", mat, "source"));
        importer.Build();
        var shader = Assert.Single(root.Snapshots.Values, s => s.TypeName == "Shader");
        Assert.Equal("BLUE", Assert.Single(root.Snapshots["AvatarMaterial.lit"]["m_ValidKeywords"].Children).GetValue<string>());
        Assert.Equal(0f, shader["passes"].Children[1]["m_State"]["culling"]["val"].GetValue<float>());
    }
}
