using Unilacrum.AssetBundle;
using Xunit;

public class UnityFsWriterTests
{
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
