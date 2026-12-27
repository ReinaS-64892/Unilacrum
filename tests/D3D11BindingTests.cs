// SPDX-License-Identifier: AGPL-3.0-or-later
using Xunit;
using F = Unilacrum.SnapshotField;
using Bindings = Unilacrum.AssetBundle.PrefabBundleWriter.D3D11Bindings;

public class D3D11BindingTests
{
    static F Number(string name, int value) => F.Scalar(name, "int", value);
    static F Name(string value) => F.Scalar("name", "string", value);
    static F Constant(string name, int offset) => F.Group("data", "Constant", [
        Name(name), Number("offset", offset), Number("size", 0), Number("type", 0),
        Number("rows", 1), Number("columns", 4), F.Scalar("kind", "string", "Vector")
    ]);
    static F Buffer(string name, int size, params F[] fields) => F.Group("data", "Buffer", [
        Name(name), Number("size", size), F.Group("fields", "vector", fields, "Constant")
    ]);
    static F Texture(string name, int slot, int sampler) => F.Group("data", "Texture", [
        Name(name), Number("index", slot), Number("sampler", sampler),
        Number("dimension", 2), F.Scalar("ms", "bool", false)
    ]);
    static Bindings Layout(F[] buffers, params F[] textures) => new(
        F.Group("buffers", "vector", buffers, "Buffer"), F.Group("textures", "vector", textures, "Texture"));

    [Fact]
    public void SharesFieldsIndependentlyOfSlotsAndBufferSizes()
    {
        var a = Layout([Buffer("Draw", 32, Constant("Color", 0), Constant("Gain", 16))],
            Texture("Base", 0, 0));
        var b = Layout([Buffer("Light", 16, Constant("Tint", 0)),
            Buffer("Draw", 48, Constant("Color", 0), Constant("Gain", 32))],
            Texture("Detail", 0, 0), Texture("Base", 1, 1));
        var common = new Bindings([a, b]);
        var buffer = Assert.Single(common.Buffers);
        Assert.Equal("Draw", buffer.Name);
        Assert.Equal(32, buffer.Size);
        Assert.Equal("Color", Assert.Single(buffer.Fields).Name);
        Assert.Empty(common.Slots);
        Assert.Empty(common.Textures);
        var names = new Dictionary<string, int>();
        common.Register(names);
        Assert.Equal(new[] { "Draw", "Color" }, names.Keys);
        Assert.Equal(48, b.Buffers[1].Size);
    }

    [Fact]
    public void KeepsSlotWhenTwoProgramsUseDisjointConstants()
    {
        var a = Layout([Buffer("Draw", 32, Constant("A", 0))], Texture("Base", 0, 0));
        var b = Layout([Buffer("Draw", 32, Constant("B", 16))], Texture("Base", 0, 0));
        var common = new Bindings([a, b]);
        Assert.Empty(common.Buffers);
        Assert.Equal(("Draw", 0), Assert.Single(common.Slots));
        Assert.Equal("Base", Assert.Single(common.Textures).Name);
        var names = new Dictionary<string, int>();
        common.Register(names);
        Assert.Equal(new[] { "Base", "Draw" }, names.Keys);
    }

    [Fact]
    public void EmitsOnlyProgramSpecificTextureAndSamplerBindings()
    {
        var a = Layout([], Texture("Main", 0, 0));
        var b = Layout([], Texture("Main", 0, 0), Texture("Mask", 1, 2));
        var common = new Bindings([a, b]);
        Assert.Empty(common.Samplers);
        Assert.Equal((2, 1), Assert.Single(b.Samplers));
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        b.WriteVariant(writer, common);
        using var expected = new MemoryStream();
        using var wanted = new BinaryWriter(expected);
        wanted.Write(1); wanted.Write(0L); wanted.Write(0L);
        wanted.Write(2);
        wanted.Write(4); wanted.Write("Mask"u8);
        wanted.Write(0); wanted.Write(1); wanted.Write(2); wanted.Write(4);
        wanted.Write(0); wanted.Write(4); wanted.Write(1); wanted.Write(2);
        Assert.Equal(expected.ToArray(), stream.ToArray());
    }

    [Fact]
    public void RejectsInvalidBindingsEvenWhenOnlyOneVariantUsesThem()
    {
        Assert.Throws<InvalidDataException>(() => Layout([Buffer("Draw", 16, Constant("A", 16))]));
        Assert.Throws<InvalidDataException>(() => Layout([Buffer("Light", 30)]));
        Assert.Throws<InvalidDataException>(() => Layout([], Texture("Mask", 128, 0)));
        Assert.Throws<InvalidDataException>(() => Layout([], Texture("Mask", 0, 16)));
    }
}
