// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;

public class TextureBlockTests
{
    static AvatarProfile Profile() => new(new("Example.dll", "Example", "Descriptor"),
        new("Example.dll", "Example", "Pipeline"), Vector3.Zero) { CompressTextures = true };

    [Fact]
    public void AuthorSuppliedLevelsHaveIndependentPaddedBlocks()
    {
        // 7x5, 3x2, 1x1. Red, green, blue levels must not be regenerated.
        byte[] input = new byte[42 * 4];
        for (int i = 0; i < 42; i++)
        {
            input[4 * i + (i < 35 ? 0 : i < 41 ? 1 : 2)] = 255;
            input[4 * i + 3] = 255;
        }
        foreach (bool native in TextureBlockEncoder.NativeAvailable ? new[] { true, false } : new[] { false })
        {
            var encoded = TextureBlockEncoder.Encode(input, 7, 5, 3, TextureBlockFormat.BC1, true, native);
            Assert.Equal(6 * 8, encoded.Length);
            Assert.Equal(0xf800, BitConverter.ToUInt16(encoded, 0));
            Assert.Equal(0x07e0, BitConverter.ToUInt16(encoded, 32));
            Assert.Equal(0x001f, BitConverter.ToUInt16(encoded, 40));
        }
        Assert.Equal(96, TextureBlockEncoder.ByteCount(7, 5, 3, TextureBlockFormat.Astc4x4));
        Assert.Equal(64, TextureBlockEncoder.ByteCount(7, 5, 3, TextureBlockFormat.Astc6x6));
        Assert.Throws<ArgumentException>(() => TextureBlockEncoder.ByteCount(7, 5, 4, TextureBlockFormat.BC1));
        Assert.Throws<InvalidDataException>(() => TextureBlockEncoder.Encode(input, 7, 5, 2, TextureBlockFormat.BC1, true));
        Assert.Throws<ArgumentOutOfRangeException>(() => TextureBlockEncoder.ByteCount(4, 4, 1, (TextureBlockFormat)47));
    }

    [Fact]
    public void SelectsFormatFromPlatformAndEntireMipChainWithoutChangingScene()
    {
        byte[] pixels = Enumerable.Repeat((byte)255, 4 * 21).ToArray();
        var scene = new SceneDocument();
        var opaque = scene.AddTexture("a", "A", 4, 4, pixels, 3);
        pixels[^1] = 32;
        var alpha = scene.AddTexture("b", "B", 4, 4, pixels, 3);
        var tiny = scene.AddTexture("c", "C", 2, 2, new byte[16]);
        static ObjectSnapshot Hint(int format, bool normal = false) => new("AvatarTexture.a", "Texture2D", [
            SnapshotField.Scalar("m_TextureFormat", "int", format),
            SnapshotField.Scalar("normalMap", "bool", normal)]);
        static PrefabBundleWriter.PackedTexture Pack(SceneTexture img, ObjectSnapshot settings = null) =>
            PrefabBundleWriter.PackTexture(img, settings, Profile());
        Assert.Equal(TextureBlockFormat.BC1, Pack(opaque).Format);
        Assert.Equal(TextureBlockFormat.BC3, Pack(alpha).Format);
        Assert.Equal(TextureBlockFormat.BC7, Pack(opaque, Hint(25)).Format);
        Assert.Equal(TextureBlockFormat.BC3, Pack(opaque, Hint(-1, true)).Format);
        Assert.Null(Pack(opaque, Hint(4)).Data);
        Assert.Null(Pack(opaque, Hint(50)).Data);
        Assert.Null(Pack(tiny).Data);
        Assert.True(alpha.Rgba32.SequenceEqual(pixels));
        Assert.Equal(255, opaque.Rgba32[^1]);
    }

    [Theory]
    [InlineData(BundleTarget.Android)]
    [InlineData(BundleTarget.iOS)]
    public void MobileUsesAstcWithoutDxtNormalSwizzle(BundleTarget target)
    {
        var image = new SceneDocument().AddTexture("a", "A", 7, 5, new byte[42 * 4], 3, linear: true);
        var profile = Profile();
        profile.EncodeTexture = (source, format, swizzle) =>
        {
            Assert.Same(image, source);
            Assert.False(swizzle);
            return new byte[TextureBlockEncoder.ByteCount(7, 5, 3, format)];
        };
        PrefabBundleWriter.PackedTexture Pack(int hint) => PrefabBundleWriter.PackTexture(image,
            new ObjectSnapshot("AvatarTexture.a", "Texture2D", [
                SnapshotField.Scalar("m_TextureFormat", "int", hint),
                SnapshotField.Scalar("normalMap", "bool", true)]), profile, target);
        Assert.Equal(TextureBlockFormat.Astc6x6, Pack(-1).Format);
        Assert.Equal(64, Pack(-1).Data.Length);
        for (int id = 48; id <= 53; id++)
        {
            Assert.Equal((TextureBlockFormat)id, Pack(id).Format);
            Assert.Equal((TextureBlockFormat)id, Pack(id + 6).Format);
        }
        Assert.Null(Pack(4).Data);
        Assert.Null(Pack(12).Data);
        Assert.Equal(40096, TextureBlockEncoder.ByteCount(256, 256, 9, TextureBlockFormat.Astc6x6));
    }

    [Fact]
    public void WritesBothTextureSizesAndFormatBeforeBundleCompression()
    {
        var scene = new SceneDocument();
        var node = scene.CreateGameObject("Sample");
        node.MeshId = scene.AddMesh("mesh", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2],
            normals: [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ], uv0: [Vector2.Zero, Vector2.UnitX, Vector2.UnitY]).Id;
        var img = scene.AddTexture("image", "UniqueBlockTest", 32, 16, new byte[4 * (512 + 128)], 2);
        node.MaterialId = scene.AddMaterial("paint", Vector3.One, [
            new SceneTextureBinding("image", "DiffuseColor", "", "UV0", Matrix3x2.Identity, embedded: true)
        ]).Id;
        byte[] Write(bool compress)
        {
            using var output = new MemoryStream();
            var profile = Profile();
            profile.CompressTextures = compress;
            PrefabBundleWriter.Write(output, scene, "avatar", BundleTarget.StandaloneWindows64,
                BundleCompression.None, profile);
            return output.ToArray();
        }
        using var mobile = new MemoryStream();
        void WriteMobile() => PrefabBundleWriter.Write(mobile, scene, "mobile", BundleTarget.Android);
        if (TextureBlockEncoder.NativeAvailable)
        {
            WriteMobile();
            byte[] bytes = mobile.ToArray();
            int header = bytes.AsSpan().IndexOf("UniqueBlockTest"u8) + 20;
            Assert.Equal(384, BitConverter.ToInt32(bytes, header + 8));
            Assert.Equal(50, BitConverter.ToInt32(bytes, header + 16));
            Assert.True(bytes.AsSpan(header).IndexOf(TextureBlockEncoder.Encode(img.Rgba32, 32, 16, 2,
                TextureBlockFormat.Astc6x6, true)) > 24);
        }
        else Assert.Throws<NotSupportedException>(WriteMobile);
        var packed = Write(true);
        var raw = Write(false);
        Assert.True(raw.Length > packed.Length + 1500);
        int offset = packed.AsSpan().IndexOf("UniqueBlockTest"u8);
        Assert.True(offset > 0);
        // Name + padding, optional-alpha flag, width, height, complete size, stripped, format, mips.
        int start = offset + 20;
        Assert.Equal([32, 16, 640, 0, 12, 2], Enumerable.Range(0, 6).Select(i => BitConverter.ToInt32(packed, start + 4 * i)));
        var blocks = TextureBlockEncoder.Encode(img.Rgba32, 32, 16, 2, TextureBlockFormat.BC3, true);
        int at = packed.AsSpan(start).IndexOf(blocks);
        Assert.True(at > 24);
        Assert.Equal(blocks.Length, BitConverter.ToInt32(packed, start + at - 4));
    }

    [Fact]
    public void LinearHalfPanoramaPreservesRadianceWithoutBlockCompression()
    {
        var scene = new SceneDocument();
        var image = scene.AddTexture("sky", "Sky", 4, 2, new byte[40], 2, linear: true);
        var pixels = new byte[80];
        for (int i = 0; i < 10; i++)
        {
            BitConverter.TryWriteBytes(pixels.AsSpan(8 * i), (Half)(i < 8 ? 4f : 2f));
            BitConverter.TryWriteBytes(pixels.AsSpan(8 * i + 6), (Half)1f);
        }
        ObjectSnapshot Settings(string type, byte[] data) => new("AvatarTexture.sky", type,
            [SnapshotField.Scalar("rgbaHalf", "bytes", data)]);
        var settings = Settings("Cubemap", pixels);
        var packed = PrefabBundleWriter.PackTexture(image, settings, Profile());
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        PrefabBundleWriter.Texture(writer, image, settings, packed);
        var payload = bytes.ToArray();
        Assert.Equal([2, 2, 40, 0, 17, 2], Enumerable.Range(0, 6).Select(i => BitConverter.ToInt32(payload, 12 + 4 * i)));
        for (int face = 0; face < 6; face++)
        {
            Assert.Equal((Half)4f, BitConverter.ToHalf(payload, 100 + face * 40));
            Assert.Equal((Half)2f, BitConverter.ToHalf(payload, 132 + face * 40));
        }
        Assert.Equal(pixels, PrefabBundleWriter.PackTexture(image, Settings("Texture2D", pixels), Profile()).Data);
        Assert.Throws<InvalidDataException>(() => PrefabBundleWriter.PackTexture(image, Settings("Cubemap", pixels[..^1]), Profile()));
    }

    [Fact]
    public void PanoramaUsesPlayerFaceOrderAndIndependentMipChains()
    {
        var pixels = new List<byte>();
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 16; x++)
                pixels.AddRange([(byte)x, (byte)y, 0, 255]);
        pixels.AddRange(Enumerable.Repeat((byte)255, 8 * 4 * 4));
        var scene = new SceneDocument();
        var image = scene.AddTexture("sky", "Sky", 16, 8, pixels.ToArray(), 2);
        var settings = new ObjectSnapshot("AvatarTexture.sky", "Cubemap", []);
        var profile = Profile();
        var packed = PrefabBundleWriter.PackTexture(image, settings, profile);
        Assert.Equal(TextureBlockFormat.BC1, packed.Format);
        Assert.Equal(6 * (32 + 8), packed.Data.Length);

        profile.CompressTextures = false;
        var raw = PrefabBundleWriter.PackTexture(image, settings, profile);
        int stride = 4 * (64 + 16);
        Assert.Equal(6 * stride, raw.Data.Length);
        for (int i = 0; i < 6; i++)
        {
            int at = i * stride + 4 * (4 * 8 + 4);
            Assert.Equal(new byte[] { 12, 4, 12, 12, 8, 15 }[i], raw.Data[at]);
            Assert.Equal(new byte[] { 4, 4, 7, 0, 4, 4 }[i], raw.Data[at + 1]);
            Assert.Equal(255, raw.Data[i * stride + 4 * 64]);
        }
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        PrefabBundleWriter.Texture(writer, image, settings, raw);
        var payload = bytes.ToArray();
        Assert.Equal([8, 8, stride, 0, 4, 2], Enumerable.Range(0, 6).Select(i => BitConverter.ToInt32(payload, 12 + 4 * i)));
        Assert.Equal(6, BitConverter.ToInt32(payload, 52));
        Assert.Equal(4, BitConverter.ToInt32(payload, 56));
        Assert.Equal(raw.Data.Length, BitConverter.ToInt32(payload, 96));
        Assert.Equal(100 + 6 * stride + 20, payload.Length);
        var invalid = scene.AddTexture("bad", "Bad", 4, 4, new byte[64]);
        Assert.Throws<InvalidDataException>(() => PrefabBundleWriter.PackTexture(invalid, settings, profile));
    }
}
