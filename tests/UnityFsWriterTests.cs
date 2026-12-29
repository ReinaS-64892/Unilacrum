// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using System.Security.Cryptography;
using Unilacrum.AssetBundle;
using Xunit;

public class UnityFsWriterTests
{
    [Fact]
    public void StandaloneArchiveUsesTheBundleNameAcrossDifferentContents()
    {
        const string expected = "CAB-acc4d5991ef52ee9ced7ae04a3e79dbb";
        foreach (string root in new[] { "One", "Two" })
        {
            var scene = new Unilacrum.SceneDocument();
            scene.CreateGameObject(root);
            using var output = new MemoryStream();
            PrefabBundleWriter.Write(output, scene, "sample", BundleTarget.StandaloneWindows64);
            Assert.Contains(expected, System.Text.Encoding.ASCII.GetString(output.ToArray()));
        }
    }

    [Fact]
    public void UploadArchiveAndResourceUseTheCompleteBundleFilenameInDigestOrder()
    {
        const string name = "prefab-id-v1_avtr_12345678-abcd-4321-8765-abcdef123456_3837272332.prefab.unity3d";
        const string cab = "CAB-12b5f8cbb5104c823214b941dc438221";
        var id = UnityFsWriter.ArchiveId(name);
        Assert.Equal(cab, UnityFsWriter.ArchiveName(id));
        Assert.Equal(cab + ".resource", UnityFsWriter.ResourceName(id));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(14)]
    [InlineData(15)]
    [InlineData(270)]
    [InlineData(271)]
    [InlineData(1048576)]
    public void ShaderLiteralBlockRoundTripsWithoutMatchSearch(int length)
    {
        var data = new byte[length];
        new Random(13).NextBytes(data);
        var block = PrefabBundleWriter.LiteralShader(data);
        var decoded = new byte[length];
        Assert.Equal(length, K4os.Compression.LZ4.LZ4Codec.Decode(block.Span, decoded));
        Assert.True(data.AsSpan().SequenceEqual(decoded));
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
    public void UncompressedResourceStartsItsOwnBlockAfterTheShortTail()
    {
        var file = new byte[UnityFsWriter.ChunkSize + 1];
        byte[] audio = [1, 2, 3];
        using var output = new MemoryStream();
        UnityFsWriter.Write(output, Guid.Empty, file, BundleCompression.None, audio);
        // Three block records and two directory entries.
        Assert.Equal(64 + 192 + file.Length + audio.Length, output.Length);
    }

    [Fact]
    public void StreamingRecordsProduceTheSameEnvelopeAcrossChunkBoundaries()
    {
        var file = new byte[UnityFsWriter.ChunkSize + 17];
        new Random(23).NextBytes(file);
        byte[] audio = [1, 2, 3];
        using var contiguous = new MemoryStream();
        using var streamed = new MemoryStream();
        UnityFsWriter.Write(contiguous, Guid.Empty, file, BundleCompression.None, audio);
        UnityFsWriter.WriteUncompressed(streamed, Guid.Empty, file.Length, destination =>
        {
            destination.Write(file.AsSpan(0, 53));
            destination.Write(file.AsSpan(53));
        }, audio);
        Assert.True(contiguous.ToArray().AsSpan().SequenceEqual(streamed.ToArray()));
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
        CheckRawLzma(source, compressed);

        if (SevenZipLzma.Resolve(Environment.GetEnvironmentVariable("ULAC_7ZIP"), false) is string executable)
        {
            foreach (var mode in new[] { BundleCompression.Lzma7Zip, BundleCompression.LzmaFast, BundleCompression.LzmaParallel })
            {
                input.Position = 0;
                compressed.SetLength(0);
                SevenZipLzma.Encode(executable, input, compressed, mode);
                CheckRawLzma(source, compressed);
            }
        }
    }

    static void CheckRawLzma(byte[] source, MemoryStream compressed)
    {
        compressed.Position = 0;
        byte[] properties = new byte[5];
        compressed.ReadExactly(properties);
        Assert.Equal(new byte[] { 0x5d, 0, 0, 8, 0 }, properties);
        var decoder = new SevenZip.Compression.LZMA.Decoder();
        decoder.SetDecoderProperties(properties);
        var decoded = new byte[source.Length];
        using var output = new MemoryStream(decoded);
        decoder.Code(compressed, output, compressed.Length - compressed.Position, -1, null);
        Assert.Equal(compressed.Length, compressed.Position);
        Assert.Equal(source.Length, output.Position);
        Assert.Equal(source, decoded);
    }

    [Theory]
    [InlineData(false, "28151E225070DBA736FF6448CF8861612EA65A20EA3B629D37858A06185523E3")]
    [InlineData(true, "9E3C92E806697C935D8BF7F8CFAE3A664DD2B504C15A9FB579F6062428C4F453")]
    public void AutoCompressionUsesSevenZipWhenAvailable(bool resource, string expected)
    {
        // Unity 6000.0.67f1 ContentBuildInterface.ArchiveAndCompress, LZMA,
        // one synthetic CAB file and optionally the same bytes as .resource.
        var id = Guid.Parse("00112233445566778899aabbccddeeff");
        var data = new byte[131073];
        new Random(17).NextBytes(data);
        for (int i = 1024; i < data.Length; i += 3) data[i] = data[i % 1024];
        byte[] Write(BundleCompression compression)
        {
            using var output = new MemoryStream();
            UnityFsWriter.Write(output, id, data, compression, resource ? data : default);
            return output.ToArray();
        }

        byte[] fast = Write(BundleCompression.LzmaFast);
        byte[] parallel = Write(BundleCompression.LzmaParallel);
        Assert.NotEmpty(fast);
        Assert.NotEmpty(parallel);
        byte[] actual = Write(BundleCompression.LzmaAuto);
        if (SevenZipLzma.Resolve(Environment.GetEnvironmentVariable("ULAC_7ZIP"), false) == null)
        {
            Assert.Equal(Write(BundleCompression.Lzma), actual);
            Assert.Equal(actual, fast);
            Assert.Equal(actual, parallel);
            Assert.Throws<FileNotFoundException>(() => Write(BundleCompression.Lzma7Zip));
            return;
        }
        Assert.Equal(expected, Convert.ToHexString(SHA256.HashData(actual)));
        Assert.Equal(Write(BundleCompression.Lzma7Zip), actual);
    }

    [Fact]
    public void SevenZipOverrideRequiresAnAbsolutePathAndSupportsManagedOptOut()
    {
        Assert.Null(SevenZipLzma.Resolve("managed", false));
        Assert.Throws<FileNotFoundException>(() => SevenZipLzma.Resolve("managed", true));
        Assert.Throws<FileNotFoundException>(() => SevenZipLzma.Resolve("./7z", false));
        string missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Assert.Throws<FileNotFoundException>(() => SevenZipLzma.Resolve(missing, false));
        Assert.Equal(Environment.ProcessPath, SevenZipLzma.Resolve(Environment.ProcessPath, true));
    }

    [Fact]
    public void RejectsNonLzmaZipOutput()
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        using (var file = archive.CreateEntry("Payload").Open())
            file.Write(new byte[1024]);
        Assert.Throws<InvalidDataException>(() => SevenZipLzma.KeepLzmaStream(output, 1024));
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
