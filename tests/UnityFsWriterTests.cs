using Unilacrum.AssetBundle;
using Xunit;

public class UnityFsWriterTests
{
    [Fact]
    public void UploadArchiveAndResourceUseTheCompleteBundleFilenameInDigestOrder()
    {
        const string name = "prefab-id-v1_avtr_12345678-abcd-4321-8765-abcdef123456_3837272332.prefab.unity3d";
        const string cab = "CAB-12b5f8cbb5104c823214b941dc438221";
        var id = UnityFsWriter.ArchiveId(name);
        Assert.Equal(cab, UnityFsWriter.ArchiveName(id));
        Assert.Equal(cab + ".resource", UnityFsWriter.ResourceName(id));
    }

    // Synthetic padding exercises the envelope only. Never parse generated bundles.
    [Theory]
    [InlineData(1, 96)]
    [InlineData(131072, 96)]
    [InlineData(131073, 112)]
    [InlineData(262145, 112)]
    public void AccountsForBlockTableAndAlignment(int size, int paddedTable)
    {
        using var output = new MemoryStream();
        UnityFsWriter.Write(output, Guid.Empty, new byte[size], BundleCompression.None);
        Assert.Equal(64 + paddedTable + size, output.Length);
        Assert.True(output.CanWrite);
    }

    [Fact]
    public void CompressesRepetitionAndStoresTinyTailVerbatim()
    {
        long Size(int count)
        {
            using var output = new MemoryStream();
            UnityFsWriter.Write(output, Guid.Empty, new byte[count], BundleCompression.Lz4);
            return output.Length;
        }
        Assert.Equal(161, Size(1));
        var one = Size(131072);
        Assert.InRange(one, 161, 2048);
        Assert.Equal(one + 16 + 1, Size(131073));
    }

    [Fact]
    public void HighCompressionPacksTheDirectoryEvenWithAVerbatimDataBlock()
    {
        using var output = new MemoryStream();
        UnityFsWriter.Write(output, Guid.Empty, new byte[1], BundleCompression.Lz4HC);
        // One uncompressed data byte follows a smaller, still aligned table.
        Assert.InRange(output.Length, 81, 145);
        Assert.Equal(1, output.Length % 16);
    }

    [Fact]
    public void LzmaSpansBothPayloadsAndCompressesAcrossTheirBoundary()
    {
        var pattern = new byte[UnityFsWriter.ChunkSize + 1];
        new Random(42).NextBytes(pattern);
        long Size(byte[] file, byte[] audio)
        {
            using var output = new MemoryStream();
            UnityFsWriter.Write(output, Guid.Empty, file, BundleCompression.Lzma, audio);
            return output.Length;
        }

        // A second copy in the resource reuses the same LZMA dictionary.
        long single = Size(pattern, []);
        long repeated = Size(pattern, pattern);
        Assert.InRange(repeated, single + 1, single + 1024);
        var other = new byte[pattern.Length];
        new Random(43).NextBytes(other);
        Assert.True(Size(pattern, other) > single + other.Length / 2);
        Assert.InRange(Size(new byte[3 * UnityFsWriter.ChunkSize], []), 1, 1024);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(32948)]
    [InlineData(131073)]
    public void RawLzmaStreamTerminatesWithoutAnExternalLength(int size)
    {
        // Synthetic codec input only. No UnityFS envelope or assets.
        var source = new byte[size];
        new Random(17).NextBytes(source);
        using var input = new MemoryStream(source);
        using var compressed = new MemoryStream();
        UnityFsWriter.WriteLzma(input, compressed);
        compressed.Position = 0;
        byte[] properties = new byte[5];
        compressed.ReadExactly(properties);
        Assert.Equal(new byte[] { 0x5d, 0, 0, 8, 0 }, properties);
        var decoder = new SevenZip.Compression.LZMA.Decoder();
        decoder.SetDecoderProperties(properties);
        var decoded = new byte[size];
        using var output = new MemoryStream(decoded);
        decoder.Code(compressed, output, compressed.Length - compressed.Position, -1, null);
        Assert.Equal(compressed.Length, compressed.Position);
        Assert.Equal(size, output.Position);
        Assert.Equal(source, decoded);
    }

    [Fact]
    public void RejectsInvalidInputsBeforeWriting()
    {
        using var output = new MemoryStream();
        Assert.Throws<ArgumentException>(() =>
            UnityFsWriter.Write(output, Guid.Empty, Array.Empty<byte>(), BundleCompression.None));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            UnityFsWriter.Write(output, Guid.Empty, new byte[1], (BundleCompression)99));
        Assert.Equal(0, output.Length);
        output.WriteByte(1);
        Assert.Throws<ArgumentException>(() =>
            UnityFsWriter.Write(output, Guid.Empty, new byte[1], BundleCompression.None));
        Assert.Equal(1, output.Length);
    }
}
