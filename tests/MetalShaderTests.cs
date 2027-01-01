// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Unilacrum.AssetBundle;
using Unilacrum.Prefabs;
using Xunit;

public class MetalShaderTests
{
    [Fact]
    public void ForwardPassPreservesCompilerOutputAndChannelOrder()
    {
        var stages = new[] {
            new MetalStage { Source = "vertex input", Channels = [0, 4, 3] },
            new MetalStage { Source = "fragment input" }
        };
        using var pass = new MemoryStream();
        using var writer = new BinaryWriter(pass);
        byte[] table = PrefabBundleWriter.MetalPass(writer, stages);
        int Word(int offset) => BitConverter.ToInt32(table, offset);
        Assert.Equal(4, Word(0));
        Assert.Contains("FORWARDBASE", Encoding.UTF8.GetString(pass.ToArray()));
        foreach (int index in new[] { 1, 3 })
        {
            int record = Word(4 + 12 * index);
            var stage = stages[index / 2];
            Assert.Equal(index == 1 ? 23 : 24, Word(record + 4));
            int start = record + 32;
            Assert.Equal(0xf00dcafeu, (uint)Word(start));
            Assert.Equal("xlatMtlMain\0", Encoding.ASCII.GetString(table, start + Word(start + 4), 12));
            int offset = Word(start + 12);
            Assert.Equal(stage.Source, Encoding.UTF8.GetString(table, start + offset, Word(record + 28) - offset));
            int channels = start + ((Word(record + 28) + 3) & ~3);
            Assert.Equal(index == 1 ? 0x19 : 0, Word(channels));
            Assert.Equal(stage.Channels, Enumerable.Range(0,Word(channels+4)).Select(i=>Word(channels+8+i*8)));
        }
    }

    [Theory]
    [InlineData("Standard Lite")]
    [InlineData("Toon Standard")]
    [InlineData("MatCap Lit")]
    [InlineData("Bumped Diffuse")]
    public void UnsupportedMaterialsCannotSilentlyUseDiffuse(string name)
    {
        var asset = AndroidShader.ForName("VRChat/Mobile/" + name);
        Assert.Contains(name, Assert.Throws<NotSupportedException>(() =>
            ShaderLabCompiler.MetalSource("", asset, "")).Message);
    }

    [Fact]
    public void ToonProgramIsPreservedAndUnknownIncludesAreRejected()
    {
        var asset = AndroidShader.ForName("VRChat/Mobile/Toon Lit");
        const string body = "float4 frag() : SV_Target { return 0.75; }";
        Assert.Contains(body, ShaderLabCompiler.MetalSource($"CGPROGRAM\n{body}\nENDCG", asset, ""));
        Assert.Throws<InvalidDataException>(() => ShaderLabCompiler.MetalSource(
            "CGPROGRAM\n#include \"other.cginc\"\nENDCG", asset, ""));
    }

    [Fact]
    public void IncompletePackageDoesNotFallBackToSystemCompilers()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            Assert.Throws<FileNotFoundException>(() =>
                ShaderLabCompiler.CompileMetalStages("", dir.FullName, dir.FullName));
        }
        finally { dir.Delete(); }
    }

    sealed class ToolchainFactAttribute : FactAttribute
    {
        public ToolchainFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ULAC_TEST_METAL")))
                Skip = "Set ULAC_TEST_METAL to the absolute Metal tools directory.";
        }
    }

    [ToolchainFact]
    public void CompileTexturedHlslAndReflectLiveBindings()
    {
        const string source = """
            cbuffer Transform { float4x4 matrixVP; };
            float4 tint;
            Texture2D _MainTex;
            SamplerState sampler_MainTex;
            struct Input { float4 vertex : POSITION; float2 uv : TEXCOORD0; float4 color : COLOR; };
            struct V { float4 p : SV_POSITION; float2 uv : TEXCOORD0; float4 color : COLOR; };
            V vert(Input v) {
                V o; o.p = mul(matrixVP, v.vertex); o.uv = v.uv; o.color = v.color; return o;
            }
            float4 frag(V i) : SV_Target { return tint * i.color * _MainTex.Sample(sampler_MainTex, i.uv); }
            """;
        var stages = ShaderLabCompiler.CompileMetalStages(source, AppContext.BaseDirectory,
            Environment.GetEnvironmentVariable("ULAC_TEST_METAL")!);
        Assert.Equal(new[] { 0, 4, 3 }, stages[0].Channels);
        Assert.Equal("matrixVP", Assert.Single(Assert.Single(stages[0].Buffers).Fields).Name);
        Assert.Equal("tint", Assert.Single(Assert.Single(stages[1].Buffers).Fields).Name);
        Assert.Contains("[[texture(0)]]", stages[1].Source);
        if (OperatingSystem.IsMacOS())
        {
            var folder = Directory.CreateTempSubdirectory();
            try
            {
                foreach (var stage in stages)
                {
                    File.WriteAllText(Path.Combine(folder.FullName, "test.metal"), stage.Source);
                    using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                        "xcrun", "-sdk iphoneos metal -std=ios-metal2.1 -c test.metal -o test.air") {
                        WorkingDirectory = folder.FullName
                    })!;
                    proc.WaitForExit();
                    Assert.Equal(0, proc.ExitCode);
                }
            }
            finally { folder.Delete(true); }
        }
    }
}
