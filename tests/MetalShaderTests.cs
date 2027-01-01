// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Unilacrum.AssetBundle;
using Xunit;

public class MetalShaderTests
{
    [Theory]
    [InlineData("Toon Lit", true)]
    [InlineData("Diffuse", false)]
    public void ForwardPassHasSeparateParametersAndPrograms(string name, bool toon)
    {
        using var pass = new MemoryStream();
        using var writer = new BinaryWriter(pass);
        var shader = AndroidShader.ForName("VRChat/Mobile/" + name);
        byte[] table = PrefabBundleWriter.MetalPass(writer, shader);
        // Check the in-memory program table before compression, without loading a bundle.
        int Word(int offset) => BitConverter.ToInt32(table, offset);
        Assert.Equal(4, Word(0));
        Assert.Contains("FORWARDBASE", Encoding.UTF8.GetString(pass.ToArray()));
        Assert.Equal(toon ? 224 : 288, Word(Word(4) + 36));
        foreach (int index in new[] { 1, 3 })
        {
            int record = Word(4 + 12 * index);
            bool vertex = index == 1;
            Assert.Equal(vertex ? 23 : 24, Word(record + 4));
            int start = record + 32;
            Assert.Equal(0xf00dcafeu, (uint)Word(start));
            Assert.Equal("xlatMtlMain\0", Encoding.ASCII.GetString(table, start + Word(start + 4), 12));
            int offset = Word(start + 12);
            string source = Encoding.UTF8.GetString(table, start + offset, Word(record + 28) - offset);
            Assert.StartsWith($"#define VERTEX_STAGE {(vertex ? 1 : 0)}\n#define TOON_LIT {(toon ? 1 : 0)}\n", source);
            Assert.Contains("xlatMtlMain(", source);
            int channels = start + ((Word(record + 28) + 3) & ~3);
            Assert.Equal(vertex ? (toon ? 0x19 : 0x13) : 0, Word(channels));
            Assert.Equal(record + Word(8 + 12 * index), channels + (vertex ? 32 : 8));
        }
    }

    [Theory]
    [InlineData("Standard Lite")]
    [InlineData("Toon Standard")]
    [InlineData("MatCap Lit")]
    [InlineData("Bumped Diffuse")]
    public void UnsupportedMaterialsCannotSilentlyUseDiffuse(string name)
    {
        using var writer = new BinaryWriter(Stream.Null);
        var shader = AndroidShader.ForName("VRChat/Mobile/" + name);
        Assert.Contains(name, Assert.Throws<NotSupportedException>(() => PrefabBundleWriter.MetalPass(writer, shader)).Message);
    }
}
