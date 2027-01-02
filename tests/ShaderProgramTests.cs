// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using Unilacrum;
using Unilacrum.AssetBundle;
using Unilacrum.Prefabs;
using Xunit;
using static Unilacrum.ComponentValue;

public sealed partial class AvatarPrefabTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(15)]
    public void RetainsStageTablesWhenAdditionalLightProgramsFail(int failures)
    {
        string file = Path.Combine(assets, "Lights.shader");
        File.WriteAllText(file, """
            Shader "Example/Lights" { Properties {} SubShader {
                Pass { Tags { "LightMode"="ForwardBase" }
                    HLSLPROGRAM
                    #pragma vertex vert
                    #pragma fragment frag
                    ENDHLSL
                }
                Pass { Tags { "LightMode"="ForwardAdd" }
                    HLSLPROGRAM
                    #pragma vertex vert
                    #pragma fragment frag
                    ENDHLSL
                }
            } }
            """);
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Root");
        var failed = new HashSet<int>();
        var compiler = new ShaderLabCompiler(scene, _ => file, _ => throw new Exception(), (dir, count) =>
        {
            Assert.Equal(18, count);
            for (int i = 0; i < count; i++)
            {
                string path = Path.Combine(dir, i.ToString());
                if (failed.Count < failures && File.ReadAllText(path + ".hlsl").Contains("UNITY_PASS_FORWARDADD"))
                {
                    failed.Add(i);
                    continue;
                }
                foreach (string ext in new[] { ".vert", ".frag" })
                {
                    File.WriteAllText(path + ext, ext == ".vert" ? "input POSITION 0" : "");
                    File.WriteAllBytes(path + ext + ".dxbc", "DXBC"u8.ToArray());
                }
            }
        });
        Assert.True(compiler.TryAuthoredMaterial("test", Mapping(("m_SavedProperties", Mapping())), "lights"));
        var warnings = new List<string>();
        compiler.Build(failed, warnings.Add);
        Assert.Contains("ForwardAdd", Assert.Single(warnings));
        var passes = root.Snapshots["AvatarShader.0"]["passes"].Children;
        foreach (string stage in new[] { "Vertex", "Fragment" })
        {
            Assert.Equal(3, passes[0][stage]["variants"].Children.Count);
            Assert.Equal(15 - failures, passes[1][stage]["variants"].Children.Count);
        }
        root.MeshId = scene.AddMesh("tri", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]).Id;
        root.MaterialId = "test";
        using var output = new MemoryStream();
        PrefabBundleWriter.Write(output, scene, "fixture.prefab.unity3d", BundleTarget.StandaloneWindows64,
            BundleCompression.None, new AvatarProfile(new("Test.dll", "Test", "VRCAvatarDescriptor"),
                new("Test.dll", "Test", "Pipeline"), Vector3.Zero));
        var local = new AvatarProfile(new("Test.dll", "Test", "VRCAvatarDescriptor"),
            new("Test.dll", "Test", "Pipeline"), Vector3.Zero, new("Test.dll", "Test", "Marker"))
            { EncodeLocalShader = PrefabBundleWriter.LiteralShader };
        byte[] Local(int workers)
        {
            using var stream = new MemoryStream();
            PrefabBundleWriter.WriteCore(stream, scene, "fixture.prefab.unity3d", BundleTarget.StandaloneWindows64,
                BundleCompression.None, local, workers);
            return stream.ToArray();
        }
        Assert.Equal(Local(1), Local(4));
        // Unity 6000.0 retains stage mask 6 and the hardware tier table even with no programs.
        int[] header = [6, 0, 4, 0, 0, 0, 15 - failures];
        Assert.True(output.ToArray().AsSpan().IndexOf(header.SelectMany(BitConverter.GetBytes).ToArray()) >= 0);
    }

    [Theory]
    [InlineData("A B", "", 3, false)]
    [InlineData("A B", "#pragma multi_compile _ KEEP", 6, false)]
    [InlineData("A", "#pragma multi_compile _ KEEP", 6, true)]
    [InlineData("A B C D E F G", "#pragma multi_compile_local C D E F G", 3, false)]
    [InlineData("A B", "#pragma multi_compile _ KEEP\n#pragma multi_compile _ EXTRA", 12, false)]
    public void SkippedKeywordGroupsPreserveOtherVariants(string skip, string more, int expected, bool requireB)
    {
        string file = Path.Combine(assets, "Skip.shader");
        File.WriteAllText(file, $$"""
            Shader "Example/Skip" { Properties {} SubShader { Pass {
                HLSLPROGRAM
                #pragma skip_variants {{skip}}
                #pragma vertex vert
                #pragma fragment frag
                #pragma multi_compile A B
                {{more}}
                float4 vert(float4 p:POSITION):SV_Position { return p; }
                float4 frag():SV_Target { return 1; }
                ENDHLSL
            } } }
            """);
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Model");
        var importer = new ShaderLabCompiler(scene, _ => file, _ => throw new Exception(), (dir, count) =>
        {
            Assert.Equal(expected, count);
            int kept = 0;
            for (int i = 0; i < count; i++)
            {
                string job = Path.Combine(dir, i.ToString());
                string source = File.ReadAllText(job + ".hlsl");
                foreach (string name in skip.Split(' ')) Assert.DoesNotContain("#define " + name + " 1", source);
                Assert.Equal(requireB, source.Contains("#define B 1"));
                if (source.Contains("#define KEEP 1")) kept++;
                foreach (string suffix in new[] { ".vert", ".frag" })
                {
                    File.WriteAllText(job + suffix, suffix == ".vert" ? "input POSITION 0" : "");
                    File.WriteAllBytes(job + suffix + ".dxbc", "DXBC"u8.ToArray());
                }
            }
            Assert.Equal(more.Contains("KEEP") ? expected / 2 : 0, kept);
        });
        var mat = Mapping(("m_SavedProperties", Mapping()), ("m_ValidKeywords", Sequence(Text("A"), Text("D"))));
        Assert.True(importer.TryAuthoredMaterial("test", mat, "shader"));
        importer.Build();
        var shader = Assert.Single(root.Snapshots.Values, s => s.TypeName == "Shader");
        var pass = Assert.Single(shader["passes"].Children);
        Assert.Equal(expected, pass["Fragment"]["variants"].Children.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExplicitProgramsKeepStateScopeFeaturesAndIncludeBoundaries(bool category)
    {
        string folder = Directory.CreateDirectory(Path.Combine(assets, "Shader")).FullName;
        Directory.CreateDirectory(Path.Combine(folder, "Includes"));
        File.WriteAllText(Path.Combine(assets, "LICENSE"), "fixture");
        string file = Path.Combine(assets, "paint.shader");
        string source = """
            Shader "Example/Paint" {
            Properties {
                _Tint ("https://example.invalid/
                Label", color) = (1,0,0) _Size ("Size",vector) = (1,2,3)
                _CameraTex ("Camera", 2D) = "black" {}
            }
            SubShader {
                Tags { "Queue"="Transparent" }
                Stencil { Ref 7 Comp Always Pass replace }
                Blend SrcAlpha OneMinusSrcAlpha
                HLSLINCLUDE
                #if defined(USE_SRP)
                #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
                #endif
                #include "./Shader/Includes/Paint.hlsl"
                float4 Draw(float4 p:POSITION):SV_POSITION { return p; }
                ENDHLSL
                UsePass "Other/META"
                Pass { Name "Mask" ColorMask RGB Blend OFF Cull FRONT
                    HLSLPROGRAM
                    #pragma vertex Draw
                    #pragma fragment Paint
                    #pragma geometry OutlineStream
                    #pragma require geometry
                    #pragma shader_feature_local _ BRIGHT
                    #pragma multi_compile FIRST SECOND THIRD
                    #pragma multi_compile _ OPTIONAL_A OPTIONAL_B
                    #pragma dynamic_branch_local_fragment _ USE_TINT
                    ENDHLSL
                }
                Pass { Name "Show" Stencil { Comp notEqual Pass Keep } ZWrite Off
                    HLSLPROGRAM
                    #pragma vertex Draw
                    #pragma fragment Paint
                    ENDHLSL
                }
                Pass { Tags { "LightMode"="ShadowCaster" }
                    HLSLPROGRAM
                    #pragma vertex Draw
                    #pragma fragment Paint
                    #pragma multi_compile_shadowcaster
                    #pragma skip_variants SHADOWS_DEPTH SHADOWS_CUBE
                    ENDHLSL
                }
            }
            SubShader { Pass { } }
            }
            """;
        if (category)
            source = source.Insert(source.IndexOf("SubShader", StringComparison.Ordinal), "Category { ")
                .Replace("Pass { Name \"Mask\"", """
                    GrabPass { Tags { "LightMode"="Always" } "_Screen" }
                    Pass { Tags { "LightMode"="SceneSelectionPass" } }
                    Pass { Name "Mask"
                    """)
                .Replace("#pragma vertex Draw", "#pragma vertex Draw\n#pragma instancing_options procedural:Setup") + "}";
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Model");
        var importer = new ShaderLabCompiler(scene, _ => file, _ => throw new Exception(), (dir, count) =>
        {
            Assert.Equal(15, count);
            int bright = 0, enabled = 0, disabled = 0, first = 0, second = 0;
            for (int i = 0; i < count; i++)
            {
                var job = File.ReadAllText(Path.Combine(dir, i + ".hlsl"));
                Assert.Contains("#define Draw vert", job);
                Assert.Contains("#define Paint frag", job);
                Assert.Contains("float4 Paint(", job);
                Assert.DoesNotContain("Paint.hlsl", job);
                if (job.Contains("static const bool USE_TINT = true;")) enabled++;
                if (job.Contains("static const bool USE_TINT = false;")) disabled++;
                Assert.DoesNotContain("procedural:Setup", job);
                if (job.Contains("#define BRIGHT 1")) bright++;
                Assert.DoesNotContain("#define OPTIONAL_", job);
                bool geometry = job.StartsWith("// ULAC_GEOMETRY", StringComparison.Ordinal);
                if (geometry) Assert.Contains("#define OutlineStream geom", job);
                if (job.Contains("#define FIRST 1")) first++;
                if (job.Contains("#define SECOND 1")) second++;
                foreach (string stage in geometry ? new[] { ".vert", ".frag", ".geom" } : new[] { ".vert", ".frag" })
                {
                    string path = Path.Combine(dir, i + stage);
                    File.WriteAllText(path, stage == ".geom" ? "sampler sampler_linear_repeat 0\nsampler inlineSampler_bilinear_clamp_sampler 1" : "");
                    File.WriteAllBytes(path + ".dxbc", "DXBC"u8.ToArray());
                }
            }
            Assert.Equal(6, first);
            Assert.Equal(6, second);
            Assert.Equal(6, bright);
            Assert.Equal(6, enabled);
            Assert.Equal(6, disabled);
        }, p => p["fileID"].Scalar == "8400000" ? "camera.target" : null);
        var slot = Mapping(("m_Texture", Mapping(("fileID", Text("8400000")))),
            ("m_Scale", Mapping(("x", Text("2")), ("y", Text("1")))),
            ("m_Offset", Mapping(("x", Text("0")), ("y", Text("0.25")))));
        var mat = Mapping(("m_Name", Text("Paint")), ("m_SavedProperties",
            Mapping(("m_TexEnvs", Sequence(Mapping(("_CameraTex", slot)))))));
        string header = Path.Combine(folder, "Includes", "Paint.hlsl");
        File.WriteAllText(header, "#include \"Paint.hlsl\"");
        File.WriteAllText(file, source);
        Assert.False(importer.TryAuthoredMaterial("bad", mat, "cycle"));
        File.WriteAllText(header, "#include \"Color.cginc\"");
        File.WriteAllText(Path.Combine(folder, "Includes", "Color.cginc"), "float4 Paint():SV_Target { return 1; }");
        foreach (string invalid in new[] { "../Paint.hlsl", "/Paint.hlsl", "missing.hlsl", "Shader/../Shader/Includes/Paint.hlsl" })
        {
            File.WriteAllText(file, source.Replace("./Shader/Includes/Paint.hlsl", invalid));
            Assert.False(importer.TryAuthoredMaterial("bad", mat, invalid));
        }
        if (!OperatingSystem.IsWindows())
        {
            string linked = Path.Combine(assets, "Linked");
            Directory.CreateSymbolicLink(linked, folder);
            File.WriteAllText(file, source.Replace("./Shader/Includes/", "Linked/Includes/"));
            var linkedImporter = new ShaderLabCompiler(scene, _ => file, _ => "unused", (_, _) => { });
            Assert.True(linkedImporter.TryAuthoredMaterial("linked", Mapping(("m_SavedProperties", Mapping())), "linked"));
            Directory.Delete(linked);
        }
        File.WriteAllText(file, source.Replace("#pragma vertex", "#pragma geometry Geo\n#pragma vertex"));
        Assert.False(importer.TryAuthoredMaterial("bad", mat, "geometry"));
        File.WriteAllText(file, source.Replace("require geometry", "require geometry tessellation"));
        Assert.False(importer.TryAuthoredMaterial("bad", mat, "tessellation"));
        File.WriteAllText(file, source);
        Assert.True(importer.TryAuthoredMaterial("plain", mat, "paint"));
        var target = Assert.Single(root.Snapshots["AvatarMaterial.plain"]["renderTargets"].Children);
        Assert.True(target["texture"].IsReference);
        Assert.Equal("camera.target", target["texture"].GetValue<string>());
        Assert.Equal(2f, target["scaleX"].GetValue<float>());
        Assert.Equal(.25f, target["offsetY"].GetValue<float>());
        Assert.True(importer.TryAuthoredMaterial("bright", Mapping(("m_Name", Text("Bright")),
            ("m_SavedProperties", Mapping()), ("m_ValidKeywords", Sequence(Text("BRIGHT"), Text("USE_TINT"), Text("SECOND")))), "paint"));
        importer.Build();
        var shaders = root.Snapshots.Values.Where(s => s.TypeName == "Shader").ToArray();
        Assert.Equal(2, shaders.Length);
        Assert.Empty(root.Snapshots["AvatarMaterial.plain"]["m_ValidKeywords"].Children);
        Assert.Equal("BRIGHT", Assert.Single(root.Snapshots["AvatarMaterial.bright"]["m_ValidKeywords"].Children).GetValue<string>());
        foreach (var shader in shaders)
        {
            var props = shader["m_PropInfo"]["m_Props"].Children;
            Assert.Equal(3, props.Count);
            Assert.All(props.Take(2), p => Assert.Equal(1f, p["m_DefValue[3]"].GetValue<float>()));
            var passes = shader["passes"].Children;
            Assert.Equal(category ? 3 : 2, passes.Count);
            if (category)
            {
                Assert.Equal("_Screen", passes[0]["m_TextureName"].GetValue<string>());
                Assert.Single(passes[0]["m_Tags"]["tags"].Children);
            }
            int keyword = Array.IndexOf(shader["m_KeywordNames"].Children.Select(k => k.GetValue<string>()).ToArray(), "BRIGHT");
            Assert.Equal(1UL, shader["m_KeywordFlags"].Children[keyword].GetValue<ulong>());
            var variants = passes[^2]["Fragment"]["variants"].Children;
            Assert.Equal(6, variants.Count);
            Assert.Equal(3, variants.Count(v => v["keywords"].Children.Any(k => k.GetValue<long>() == keyword)));
            Assert.Equal(3, passes[^1]["Fragment"]["variants"].Children.Count);
            var samplers = passes[^2]["Geometry"]["inlineSamplers"].Children;
            Assert.Equal(1, samplers[0]["state"].GetValue<long>());
            Assert.Equal(0x55, samplers[1]["state"].GetValue<long>());
            var mask = passes[^2]["m_State"];
            var show = passes[^1]["m_State"];
            Assert.Equal(14f, mask["rtBlend0"]["colMask"]["val"].GetValue<float>());
            Assert.Equal(1f, mask["rtBlend0"]["srcBlend"]["val"].GetValue<float>());
            Assert.Equal(5f, show["rtBlend0"]["srcBlend"]["val"].GetValue<float>());
            Assert.Equal(2f, mask["stencilOp"]["pass"]["val"].GetValue<float>());
            Assert.Equal(7f, show["stencilRef"]["val"].GetValue<float>());
            Assert.Equal(6f, show["stencilOp"]["comp"]["val"].GetValue<float>());
            Assert.Equal(0f, show["zWrite"]["val"].GetValue<float>());
        }
    }

    [Fact]
    public void UsePassResolvesOnlyUnambiguousSiblingPassesAndRetainsKeywords()
    {
        var folder = Directory.CreateDirectory(Path.Combine(assets, "LocalLibrary")).FullName;
        File.WriteAllText(Path.Combine(folder, "LICENSE"), "fixture");
        var file = Path.Combine(folder, "material.shader");
        var donor = Path.Combine(folder, "shared.shader");
        const string library = """
            Shader "Example/Shared" { Properties {} SubShader {
                CGINCLUDE
                float4 helper() { return 1; }
                ENDCG
                Pass { Name "Ignored" }
                Pass { Name "Depth" Cull Front
                    CGPROGRAM
                    #pragma vertex vert
                    #pragma fragment frag
                    #pragma hull MakeHull
                    #pragma domain EvalPatch
                    #pragma require tesshw tessellation
                    #pragma shader_feature_local _ BRIGHT
                    float4 vert(float4 p:POSITION):SV_POSITION { return p; }
                    float4 frag():SV_Target { return helper(); }
                    ENDCG
                }
            }}
            """;
        File.WriteAllText(donor, library);
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Probe");
        ShaderLabCompiler Importer() => new(scene, _ => file, _ => throw new Exception(), (dir, count) =>
        {
            Assert.Equal(6, count);
            for (int i = 0; i < count; i++)
            {
                var job = File.ReadAllText(Path.Combine(dir, i + ".hlsl"));
                Assert.Contains("float4 helper()", job);
                Assert.StartsWith("// ULAC_TESSELLATION\n", job);
                Assert.Contains("#define MakeHull hull", job);
                Assert.Contains("#define EvalPatch domain", job);
                foreach (string stage in new[] { ".vert", ".frag", ".hull", ".domain" })
                {
                    var path = Path.Combine(dir, i + stage);
                    File.WriteAllText(path, "");
                    File.WriteAllBytes(path + ".dxbc", "DXBC"u8.ToArray());
                }
            }
        });
        var mat = Mapping(("m_Name", Text("Probe")), ("m_SavedProperties", Mapping()),
            ("m_ValidKeywords", Sequence(Text("BRIGHT"), Text("NOT_DECLARED"))));
        void Use(string pass) => File.WriteAllText(file,
            $$$"""Shader "Example/Main" { Properties {} SubShader { UsePass "{{{pass}}}" }}""");
        foreach (var target in new[] { "NoSuchShader/Depth", "Example/Shared/Missing", "Example/Main/Depth" })
        {
            Use(target);
            Assert.False(Importer().TryAuthoredMaterial("bad", mat, "source"));
        }
        Use("Example/Shared/DEPTH");
        File.WriteAllText(donor, library.Replace("#pragma vertex vert", "#pragma vertex vert\n#pragma hull hull"));
        string reason = "";
        Assert.False(Importer().TryAuthoredMaterial("bad", mat, "source", message => reason = message));
        Assert.Contains("Tessellation", reason);
        File.WriteAllText(donor, library.Replace("#pragma domain EvalPatch", ""));
        Assert.False(Importer().TryAuthoredMaterial("bad", mat, "source"));
        File.WriteAllText(donor, library);
        File.WriteAllText(Path.Combine(folder, "duplicate.shader"), library);
        Assert.False(Importer().TryAuthoredMaterial("bad", mat, "source"));
        File.Delete(Path.Combine(folder, "duplicate.shader"));
        var importer = Importer();
        Assert.True(importer.TryAuthoredMaterial("good", mat, "source"));
        importer.Build();
        var shader = Assert.Single(root.Snapshots.Values, s => s.TypeName == "Shader");
        var pass = Assert.Single(shader["passes"].Children);
        Assert.Equal(6, pass["Hull"]["variants"].Children.Count);
        Assert.Equal(6, pass["Domain"]["variants"].Children.Count);
        Assert.Equal(1f, pass["m_State"]["culling"]["val"].GetValue<float>());
        Assert.Equal("BRIGHT", Assert.Single(root.Snapshots["AvatarMaterial.good"]["m_ValidKeywords"].Children).GetValue<string>());
    }

    [Fact]
    public void BuiltinParticlesUseOnlySupportedSavedKeywords()
    {
        string folder = Directory.CreateDirectory(Path.Combine(assets, "Shader")).FullName;
        Directory.CreateDirectory(Path.Combine(folder, "Includes"));
        File.WriteAllText(Path.Combine(assets, "LICENSE"), "fixture");
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Model");
        var importer = new ShaderLabCompiler(scene, _ => throw new Exception(), _ => throw new Exception(), (dir, count) =>
        {
            Assert.Equal(6, count);
            int particles = 0;
            for (int i = 0; i < count; i++)
            {
                var job = File.ReadAllText(Path.Combine(dir, i + ".hlsl"));
                if (job.Contains("UnityStandardParticles.cginc"))
                {
                    particles++;
                    Assert.Contains("#define _EMISSION 1", job);
                }
                else
                {
                    Assert.Contains("ShadeVertexLightsFull", job);
                    Assert.DoesNotContain("#define _EMISSION 1", job);
                }
                Assert.DoesNotContain("UNKNOWN", job);
                foreach (string stage in new[] { ".vert", ".frag" })
                {
                    string path = Path.Combine(dir, i + stage);
                    File.WriteAllText(path, "");
                    File.WriteAllBytes(path + ".dxbc", "DXBC"u8.ToArray());
                }
            }
            Assert.Equal(3, particles);
        });
        ComponentValue Material(string keywords) => Mapping(("m_Name", Text("Test")),
            ("m_ShaderKeywords", Text(keywords)), ("m_SavedProperties", Mapping()));
        Assert.False(importer.TryStandardParticles("unsupported", Material("EFFECT_BUMP")));
        Assert.True(importer.TryStandardParticles("one", Material("_EMISSION UNKNOWN")));
        Assert.True(importer.TryStandardParticles("two", Material("_EMISSION")));
        importer.Build();
        Assert.Equal(2, root.Snapshots.Values.Count(s => s.TypeName == "Shader"));
        var shader = root.Snapshots["AvatarShader.0"];
        Assert.Equal("VertexLit", shader["m_FallbackName"].Value);
        var pass = Assert.Single(shader["passes"].Children);
        Assert.Equal("_SrcBlend", pass["m_State"]["rtBlend0"]["srcBlend"]["name"].GetValue<string>());
        Assert.Equal("_ZWrite", pass["m_State"]["zWrite"]["name"].GetValue<string>());
    }
}
