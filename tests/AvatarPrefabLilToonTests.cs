// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using Unilacrum.AssetBundle;
using Unilacrum;
using Unilacrum.Prefabs;
using Xunit;
using static Unilacrum.ComponentValue;

public sealed partial class AvatarPrefabTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void LightVolumesConfigDependsOnHeader(bool required, bool present)
    {
        const string volumes = "VRC Light Volumes", config = "LightVolumesBuildConfig.cginc";
        string package = Path.Combine(assets, "Shader");
        string source = Directory.CreateDirectory(Path.Combine(package, "Includes", volumes)).FullName;
        string output = Directory.CreateDirectory(Path.Combine(assets, "Output")).FullName;
        File.WriteAllText(Path.Combine(assets, "LICENSE"), "license");
        File.WriteAllText(Path.Combine(source, "license.txt"), "notice");
        File.WriteAllText(Path.Combine(source, "LightVolumes.cginc"), required ? $"#include \"{config}\"" : "float value;");
        if (present) File.WriteAllText(Path.Combine(source, config), "config");
        if (required && !present)
        {
            Assert.Throws<FileNotFoundException>(() => ShaderLabCompiler.CopyLilToonFiles(package, output));
            return;
        }
        ShaderLabCompiler.CopyLilToonFiles(package, output);
        Assert.Equal(present, File.Exists(Path.Combine(output, volumes, config)));
        Assert.True(File.Exists(Path.Combine(output, volumes, "LightVolumes.cginc")));
        Assert.Equal("notice", File.ReadAllText(Path.Combine(output, volumes, "license.txt")));
    }

    [Theory]
    [InlineData("Unlit/Texture", "Unlit/Texture")]
    [InlineData("VertexLit", "Legacy Shaders/VertexLit")]
    [InlineData("Unknown/Unavailable", null)]
    public void FallbackIsSharedAcrossParticleAndMaterialShaders(string fallback, string expected)
    {
        string folder = Directory.CreateDirectory(Path.Combine(assets, "Shader")).FullName;
        // Built-in and authored shaders must work without a lilToon installation.
        string file = Path.Combine(folder, "custom.shader");
        File.WriteAllText(file, $$"""
            Shader "Example/Glass" {
            Properties { _Color ("Color", Color) = (1,1,1,1) }
            SubShader {
                Pass {
                    Name "BASE"
                    Tags { "LightMode"="ForwardBase" }
                    CGPROGRAM
                    #pragma vertex vert
                    #pragma fragment frag
                    float4 vert(float4 v:POSITION):SV_POSITION { return v; }
                    float4 frag():SV_Target { return 1; }
                    ENDCG
                }
            }
            Fallback "{{fallback}}"
            }
            """);
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Root");
        var importer = new ShaderLabCompiler(scene, _ => file, _ => throw new Exception(), (dir, count) =>
        {
            for (int i = 0; i < count; i++)
                foreach (string suffix in new[] { ".vert", ".frag" })
                {
                    string path = Path.Combine(dir, i + suffix);
                    File.WriteAllText(path, suffix == ".vert" ? "input POSITION 0" : "");
                    File.WriteAllBytes(path + ".dxbc", "DXBC"u8.ToArray());
                }
        });
        var mat = Mapping(("m_Name", Text("Test")), ("m_SavedProperties", Mapping()));
        Assert.True(importer.TryAuthoredMaterial("glass", mat, "custom"));
        Assert.True(importer.TryStandardParticles("particle", mat));
        importer.StandardMaterial(new SceneDocument().AddStandardMaterial("standard", Vector3.One, 0.5f), mat);
        importer.MobileStandardLite("mobile", mat);
        importer.MobileAdditive("add", mat);
        importer.Build();
        var deps = PrefabBundleWriter.ShaderDependencies(root.Snapshots, ["AvatarShader.0"]);
        // Observed with Unity 6000.0.67f1 in independent Windows and Linux builds.
        string GuidOf(string key) => string.Concat(root.Snapshots[key]["m_AssetGUID"].Children
            .Select(word => new string(word.GetValue<ulong>().ToString("x8").Reverse().ToArray())));
        Assert.Equal("8f718c010c86e9241a1487880427c6be", GuidOf("AvatarShader.1"));
        Assert.Equal("65df84028e671ab45a8d627525c43364", GuidOf("AvatarShader.2"));
        if (expected != null)
            Assert.Equal(fallback == "VertexLit" ? "e9091a529d116aaa1100e9994ea86742" : "17c3270fda7ef544cb876f3b9e92304a",
                GuidOf(Assert.Single(deps)));
        if (expected == null) Assert.Empty(deps);
        else Assert.Equal(expected, root.Snapshots[Assert.Single(deps)]["name"].Value);
        var all = PrefabBundleWriter.ShaderDependencies(root.Snapshots, ["AvatarShader.0", "AvatarShader.1"]);
        Assert.Equal(fallback == "Unlit/Texture" ? 2 : 1, all.Count());
    }

    [Theory]
    [InlineData(false, false, "Assets/Third Party/Renamed", false)]
    [InlineData(true, false, "Packages/another.name", false)]
    [InlineData(true, true, "Packages/jp.lilxyzw.liltoon", false)]
    [InlineData(false, false, "External", true)]
    public void ResolvesUsePassAndPreservesMaterialAndTextureSettings(bool tessellation, bool geometry,
        string installPath, bool linked)
    {
        if (linked && OperatingSystem.IsWindows()) return;
        string path = Fixture(2);
        string project = Path.Combine(assets, "project");
        string source = Path.Combine(project, "Assets");
        string package = Path.Combine(project, installPath);
        string shaders = Path.Combine(package, "Shader");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(Path.Combine(shaders, "Includes"));
        foreach (string file in Directory.GetFiles(assets))
            File.Move(file, Path.Combine(source, Path.GetFileName(file)));
        Assert.False(ShaderLabCompiler.IsLilToonShader(Path.Combine(shaders, "test.shader")));
        File.WriteAllText(Path.Combine(shaders, "Includes", "lil_pipeline_brp.hlsl"), "// fixture");
        File.WriteAllText(Path.Combine(package, "LICENSE"), "Test fixture");
        File.WriteAllText(Path.Combine(package, "Third Party Notices.md"), "Fixture third-party credits");
        File.WriteAllText(Path.Combine(shaders, "test.shader.meta"), "guid: 22222222222222222222222222222222");
        File.WriteAllText(Path.Combine(shaders, "test.shader"), """
            Shader "Test" {
            Properties {
                _Color ("Color", Color) = (1,1,1,1)
                _EmissionMap ("Emission", 2D) = "white" {}
                _MatCapTex ("MatCap", 2D) = "white" {}
                _BumpMap ("Normal", 2D) = "bump" {}
                _Strength ("Strength", Range(0,1)) = 0
            }
            SubShader {
                UsePass "Fixture/Shared/FORWARD"
                UsePass "Fixture/Shared/META"
                Pass { Tags { "LightMode" = "Never" } }
            }}
            """);
        File.WriteAllText(Path.Combine(shaders, "shared-passes.shader.meta"), "guid: abcdef0123456789abcd123456780012");
        var directives = tessellation ? "#pragma hull hull\n#pragma domain domain\n#pragma require tesshw tessellation\n" : "";
        if (geometry) directives += "#pragma geometry geom\n";
        File.WriteAllText(Path.Combine(shaders, "shared-passes.shader"), """
            Shader "Fixture/Shared" {
            SubShader { Pass {
                Name "FORWARD"
                Tags { "LightMode" = "ForwardBase" }
                Cull [_Cull]
                HLSLPROGRAM
                #pragma vertex vert
                #pragma fragment frag
                #include "lil_test.hlsl"
                ENDHLSL
            }}}
            """.Replace("#pragma vertex", directives + "#pragma vertex"));
        File.WriteAllBytes(Path.Combine(source, "mask.tga"), [
            0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 2, 0, 24, 32,
            0, 0, 255, 255, 0, 0]);
        File.WriteAllText(Path.Combine(source, "mask.tga.meta"), """
            guid: 33333333333333333333333333333333
            TextureImporter:
              mipmaps:
                sRGBTexture: 0
                enableMipMap: 1
              textureSettings:
                wrapU: 1
                filterMode: 2
            """);
        File.WriteAllText(Path.Combine(source, "a.mat"), """
            --- !u!21 &2100000
            Material:
              m_Shader: {fileID: 4800000, guid: 22222222222222222222222222222222, type: 3}
              m_CustomRenderQueue: 2001
              m_SavedProperties:
                m_Colors:
                - _Color: {r: 1, g: 0.5, b: 0, a: 1}
                m_Floats:
                - _Strength: 0.25
                - _Obsolete: 0.5
                m_TexEnvs:
                - _BumpMap:
                    m_Texture: {fileID: 0}
                    m_Scale: {x: 1, y: 1}
                    m_Offset: {x: 0, y: 0}
                - _MatCapTex:
                    m_Texture: {fileID: 2800000, guid: 33333333333333333333333333333333, type: 3}
                    m_Scale: {x: 1, y: 1}
                    m_Offset: {x: 0, y: 0}
                - _EmissionMap:
                    m_Texture: {fileID: 2800000, guid: 33333333333333333333333333333333, type: 3}
                    m_Scale: {x: 2, y: 1}
                    m_Offset: {x: 0.5, y: 0}
            """);

        // Stub the external compiler at the reflection report boundary.
        void Compile(string dir, int count)
        {
            Assert.Equal("Test fixture", File.ReadAllText(Path.Combine(dir, "liltoon-license.txt")));
            Assert.Equal("Fixture third-party credits", File.ReadAllText(Path.Combine(dir, "liltoon-notices.md")));
            Assert.Equal(3, count);
            for (int i = 0; i < count; i++)
            {
                string job = File.ReadAllText(Path.Combine(dir, i + ".hlsl"));
                Assert.Contains("lil_test.hlsl", job);
                string beforeInclude = job.Split("#include")[0];
                Assert.Contains("#define LIL_FEATURE_MatCapTex", beforeInclude);
                Assert.Contains("#define LIL_FEATURE_EmissionMap", beforeInclude);
                Assert.DoesNotContain("LIL_FEATURE_BumpMap", job);
                Assert.Equal(tessellation, job.Contains("// ULAC_TESSELLATION"));
                Assert.Equal(geometry, job.StartsWith("// ULAC_GEOMETRY", StringComparison.Ordinal));
                var stages = new List<string> { ".vert", ".frag" };
                if (geometry) stages.Add(".geom");
                if (tessellation) stages.AddRange([".hull", ".domain"]);
                foreach (string suffix in stages)
                {
                    string file = Path.Combine(dir, i + suffix);
                    File.WriteAllText(file, suffix == ".vert" ? "input POSITION 0" : """
                        sampler sampler_point_repeat 0
                        sampler sampler_linear_repeat 1
                        sampler lil_sampler_trilinear_repeat 2
                        sampler sampler_point_clamp 3
                        sampler lil_sampler_linear_clamp 4
                        sampler sampler_trilinear_clamp 5
                        """);
                    File.WriteAllBytes(file + ".dxbc", "DXBC"u8.ToArray());
                }
            }
        }
        if (linked)
        {
            foreach (string suffix in new[] { "", ".meta" })
                File.CreateSymbolicLink(Path.Combine(source, "linked.shader" + suffix),
                    Path.Combine(shaders, "test.shader" + suffix));
        }
        var scene = AvatarPrefab.Import(source, Path.Combine(source, Path.GetFileName(path)), this,
            compileLilToon: Compile).Scene;
        var snapshots = scene.Roots.Single().Snapshots;
        var material = snapshots["AvatarMaterial." + scene.Materials.Single().Key];
        Assert.Single(material["m_Floats"].Children);
        var pass = Assert.Single(snapshots["AvatarShader.0"]["passes"].Children);
        Assert.Equal("Fixture/Shared/FORWARD", pass["usePass"]["m_UseName"].GetValue<string>());
        var deps = PrefabBundleWriter.ShaderDependencies(snapshots, ["AvatarShader.0"]);
        Assert.Equal("AvatarShader.1", Assert.Single(deps));
        Assert.Empty(PrefabBundleWriter.ShaderDependencies(snapshots, ["AvatarShader.0", "AvatarShader.1"]));
        using var bundle = new MemoryStream();
        PrefabBundleWriter.Write(bundle, scene, "fixture.prefab.unity3d", BundleTarget.StandaloneWindows64,
            BundleCompression.None, new AvatarProfile(new("Test.dll", "Test", "VRCAvatarDescriptor"),
                new("Test.dll", "Test", "Pipeline"), Vector3.Zero));
        Assert.True(bundle.ToArray().AsSpan().IndexOf("Fixture/Shared/FORWARD"u8) >= 0);
        if (tessellation)
        {
            // Stage masks, SM5 program types and requirements from our triangle in Unity 6000.0.
            var data = bundle.ToArray();
            bool ContainsWords(params int[] words) => data.AsSpan().IndexOf(words.SelectMany(BitConverter.GetBytes).ToArray()) >= 0;
            Assert.True(ContainsWords(geometry ? 62 : 54, 0, 4, 0, 0, 0, 3));
            int requirements = geometry ? 0x13dfeb : 0x13cfeb;
            foreach (int type in new[] { 16, 18, 21, 22 }) Assert.True(ContainsWords(requirements, 0, type));
            Assert.Equal(geometry, ContainsWords(requirements, 0, 20));
        }
        // Count followed by (state, slot) pairs from a synthetic Windows shader.
        int[] bindings = [6, 0, 0, 1, 1, 2, 2, 0x54, 3, 0x55, 4, 0x56, 5];
        Assert.True(bundle.ToArray().AsSpan().IndexOf(bindings.SelectMany(BitConverter.GetBytes).ToArray()) >= 0);
        var image = scene.Textures.Single().Value;
        Assert.True(image.Linear);
        Assert.Equal(TextureWrap.Clamp, image.WrapU);
        Assert.Equal(TextureFilter.Trilinear, image.Filter);
        Assert.Equal(2, image.MipCount);
        Assert.Equal(new byte[] { 128, 0, 128, 255 }, image.Rgba32.ToArray()[8..]);

        // Two different shader assets using one library must compile a
        // single set of variants with the union of both texture features.
        var shared = new SceneDocument();
        var root = shared.CreateGameObject("Shared");
        shared.AddTexture("mask", "Mask", 1, 1, [0, 0, 0, 255]);
        var importer = new ShaderLabCompiler(shared, _ => Path.Combine(shaders, "test.shader"), _ => "mask", Compile);
        void Add(string id, char guid, string slot)
        {
            var env = Mapping(("m_Texture", Reference(2800000, new string('3', 32), 3)),
                ("m_Scale", Mapping(("x", Text("1")), ("y", Text("1")))),
                ("m_Offset", Mapping(("x", Text("0")), ("y", Text("0")))));
            Assert.True(importer.TryAuthoredMaterial(id, Mapping(
                ("m_SavedProperties", Mapping(("m_TexEnvs", Sequence(Mapping((slot, env))))))), new string(guid, 32)));
        }
        Add("one", '1', "_EmissionMap");
        Add("two", '2', "_MatCapTex");
        importer.Build();
        Assert.Equal("AvatarShader.2", Assert.Single(PrefabBundleWriter.ShaderDependencies(
            root.Snapshots, ["AvatarShader.0", "AvatarShader.1"])));
    }
}
