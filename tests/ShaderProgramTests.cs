// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum;
using Unilacrum.Prefabs;
using Xunit;
using static Unilacrum.ComponentValue;

public sealed partial class AvatarPrefabTests
{
    [Fact]
    public void ExplicitProgramsKeepStateScopeFeaturesAndIncludeBoundaries()
    {
        string folder = Directory.CreateDirectory(Path.Combine(assets, "Shader")).FullName;
        Directory.CreateDirectory(Path.Combine(folder, "Includes"));
        File.WriteAllText(Path.Combine(assets, "LICENSE"), "fixture");
        string file = Path.Combine(assets, "paint.shader");
        const string source = """
            Shader "Example/Paint" {
            Properties {
                _Tint ("https://example.invalid/
                Label", color) = (1,0,0) _Size ("Size",vector) = (1,2,3)
            }
            SubShader {
                Tags { "Queue"="Transparent" }
                Stencil { Ref 7 Comp Always Pass Replace }
                Blend SrcAlpha OneMinusSrcAlpha
                HLSLINCLUDE
                #include "Paint.hlsl"
                float4 Draw(float4 p:POSITION):SV_POSITION { return p; }
                ENDHLSL
                Pass { Name "Mask" ColorMask RGB Blend Off
                    HLSLPROGRAM
                    #pragma vertex Draw
                    #pragma fragment Paint
                    #pragma shader_feature_local _ BRIGHT
                    ENDHLSL
                }
                Pass { Name "Show" Stencil { Comp Equal Pass Keep } ZWrite Off
                    HLSLPROGRAM
                    #pragma vertex Draw
                    #pragma fragment Paint
                    ENDHLSL
                }
            }
            SubShader { Pass { } }
            }
            """;
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Model");
        var importer = new LilToon(scene, folder, _ => file, _ => throw new Exception(), (dir, count) =>
        {
            Assert.Equal(9, count);
            int bright = 0;
            for (int i = 0; i < count; i++)
            {
                var job = File.ReadAllText(Path.Combine(dir, i + ".hlsl"));
                Assert.Contains("#define Draw vert", job);
                Assert.Contains("#define Paint frag", job);
                Assert.Contains("float4 Paint(", job);
                Assert.DoesNotContain("Paint.hlsl", job);
                if (job.Contains("#define BRIGHT 1")) bright++;
                foreach (string stage in new[] { ".vert", ".frag" })
                {
                    string path = Path.Combine(dir, i + stage);
                    File.WriteAllText(path, "");
                    File.WriteAllBytes(path + ".dxbc", "DXBC"u8.ToArray());
                }
            }
            Assert.Equal(3, bright);
        });
        var mat = Mapping(("m_Name", Text("Paint")), ("m_SavedProperties", Mapping()));
        string header = Path.Combine(assets, "Paint.hlsl");
        File.WriteAllText(header, "#include \"Paint.hlsl\"");
        File.WriteAllText(file, source);
        Assert.False(importer.TryAuthoredMaterial("bad", mat, "cycle"));
        File.WriteAllText(header, "float4 Paint():SV_Target { return 1; }");
        foreach (string invalid in new[] { "../Paint.hlsl", "/Paint.hlsl", "missing.hlsl" })
        {
            File.WriteAllText(file, source.Replace("Paint.hlsl", invalid));
            Assert.False(importer.TryAuthoredMaterial("bad", mat, invalid));
        }
        File.WriteAllText(file, source.Replace("#pragma vertex", "#pragma geometry Geo\n#pragma vertex"));
        Assert.False(importer.TryAuthoredMaterial("bad", mat, "geometry"));
        File.WriteAllText(file, source);
        Assert.True(importer.TryAuthoredMaterial("plain", mat, "paint"));
        Assert.True(importer.TryAuthoredMaterial("bright", Mapping(("m_Name", Text("Bright")),
            ("m_SavedProperties", Mapping()), ("m_ValidKeywords", Sequence(Text("BRIGHT")))), "paint"));
        importer.Build();
        var shaders = root.Snapshots.Values.Where(s => s.TypeName == "Shader").ToArray();
        Assert.Equal(2, shaders.Length);
        foreach (var shader in shaders)
        {
            var props = shader["m_PropInfo"]["m_Props"].Children;
            Assert.Equal(2, props.Count);
            Assert.All(props, p => Assert.Equal(1f, p["m_DefValue[3]"].GetValue<float>()));
            var passes = shader["passes"].Children;
            Assert.Equal(2, passes.Count);
            var mask = passes[0]["m_State"];
            var show = passes[1]["m_State"];
            Assert.Equal(14f, mask["rtBlend0"]["colMask"]["val"].GetValue<float>());
            Assert.Equal(1f, mask["rtBlend0"]["srcBlend"]["val"].GetValue<float>());
            Assert.Equal(5f, show["rtBlend0"]["srcBlend"]["val"].GetValue<float>());
            Assert.Equal(2f, mask["stencilOp"]["pass"]["val"].GetValue<float>());
            Assert.Equal(7f, show["stencilRef"]["val"].GetValue<float>());
            Assert.Equal(3f, show["stencilOp"]["comp"]["val"].GetValue<float>());
            Assert.Equal(0f, show["zWrite"]["val"].GetValue<float>());
        }
    }

    [Fact]
    public void BuiltinParticlesUseOnlySupportedSavedKeywords()
    {
        string folder = Directory.CreateDirectory(Path.Combine(assets, "Shader")).FullName;
        Directory.CreateDirectory(Path.Combine(folder, "Includes"));
        File.WriteAllText(Path.Combine(assets, "LICENSE"), "fixture");
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Model");
        var importer = new LilToon(scene, folder, _ => throw new Exception(), _ => throw new Exception(), (dir, count) =>
        {
            Assert.Equal(3, count);
            for (int i = 0; i < count; i++)
            {
                var job = File.ReadAllText(Path.Combine(dir, i + ".hlsl"));
                Assert.Contains("#define _EMISSION 1", job);
                Assert.Contains("UnityStandardParticles.cginc", job);
                Assert.DoesNotContain("UNKNOWN", job);
                foreach (string stage in new[] { ".vert", ".frag" })
                {
                    string path = Path.Combine(dir, i + stage);
                    File.WriteAllText(path, "");
                    File.WriteAllBytes(path + ".dxbc", "DXBC"u8.ToArray());
                }
            }
        });
        ComponentValue Material(string keywords) => Mapping(("m_Name", Text("Test")),
            ("m_ShaderKeywords", Text(keywords)), ("m_SavedProperties", Mapping()));
        Assert.False(importer.TryStandardParticles("unsupported", Material("EFFECT_BUMP")));
        Assert.True(importer.TryStandardParticles("one", Material("_EMISSION UNKNOWN")));
        Assert.True(importer.TryStandardParticles("two", Material("_EMISSION")));
        importer.Build();
        var shader = Assert.Single(root.Snapshots.Values, s => s.TypeName == "Shader");
        var pass = Assert.Single(shader["passes"].Children);
        Assert.Equal("_SrcBlend", pass["m_State"]["rtBlend0"]["srcBlend"]["name"].GetValue<string>());
        Assert.Equal("_ZWrite", pass["m_State"]["zWrite"]["name"].GetValue<string>());
    }
}
