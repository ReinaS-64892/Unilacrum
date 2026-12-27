// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Unilacrum.AssetBundle;
using Xunit;

public class D3D11ProgramInfoTests
{
    // Synthetic token stream. No Unity or compiler binaries are needed.
    static byte[] Program(string code, params int[] tokens)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        void Text(string value) => w.Write(Encoding.ASCII.GetBytes(value));
        Text("prefix");
        long start = stream.Position;
        Text("DXBC");
        w.Write(new byte[20]);
        w.Write(0); w.Write(2);
        w.Write(40); w.Write(152);
        Text("ISGN"); w.Write(104);
        w.Write(3); w.Write(8);
        foreach (int name in new[] { 80, 89, 98 })
        {
            w.Write(name);
            w.Write(new byte[20]);
        }
        Text("POSITION\0TEXCOORD\0COLOR\0");
        Text(code); w.Write(8 + tokens.Length * 4);
        w.Write(0x10040); w.Write(2 + tokens.Length);
        foreach (int token in tokens) w.Write(token);
        stream.Position = start + 24;
        w.Write((int)(stream.Length - start));
        return stream.ToArray();
    }

    [Theory]
    [InlineData("SHDR")]
    [InlineData("SHEX")]
    public void CountsInstructionsAndSkipsOperandsAndCustomData(string code)
    {
        var data = Program(code, 2 << 24 | 104, 3, 2 << 24 | 56, 69, 53, 3, 31,
            1 << 24 | 69, 1 << 24 | 31, 1 << 24 | 54, 1 << 24 | 62);
        var info = D3D11ProgramInfo.Measure(data, [0, 3, 4]);
        Assert.Equal((1, 1, 1, 3), (info.Arithmetic, info.Textures, info.Flow, info.Temps));
        Assert.Equal(new[] { 0, 4, 3 }, info.Attributes);
    }

    [Fact]
    public void OnlyReordersMatchingVertexChannels()
    {
        var data = Program("SHDR", 1 << 24 | 62);
        Assert.Equal(new[] { 0, 2, 3 }, D3D11ProgramInfo.Measure(data, [0, 2, 3]).Attributes);
        Assert.Equal(new[] { 0, 4, 3 }, D3D11ProgramInfo.Measure(data, [0, 3, 4]).Attributes);
    }

    [Fact]
    public void TruncatedOrUnknownDataKeepsCaptureOrderWithoutPartialStatistics()
    {
        var inputs = new[] { 0, 3, 4 };
        foreach (var data in new[] { Array.Empty<byte>(), Program("SHDR", 1 << 24, 0),
            Program("SHDR", 1 << 24, 53), Program("SHDR", 1 << 24, 53, -1), Program("SHDR", 2 << 24 | 104) })
        {
            var info = D3D11ProgramInfo.Measure(data, inputs);
            Assert.Equal((0, 0, 0, 0), (info.Arithmetic, info.Textures, info.Flow, info.Temps));
            Assert.Same(inputs, info.Attributes);
        }
    }
}
