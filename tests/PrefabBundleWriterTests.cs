using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;

public class PrefabBundleWriterTests
{
    [Fact]
    public void AvatarPathIdsAreStableUniqueAndSigned()
    {
        using var stream = new MemoryStream();
        using var writer = new PrefabBundleWriter.RecordWriter(stream, avatar: true);
        Assert.Equal(0, writer.PathId(0));
        Assert.Equal(1, writer.PathId(1));
        var ids = Enumerable.Range(2, 65536).Select(i => writer.PathId(i)).ToHashSet();
        Assert.Equal(65536, ids.Count);
        Assert.DoesNotContain(0L, ids);
        Assert.DoesNotContain(1L, ids);
        Assert.Contains(ids, id => id < 0);
        Assert.Contains(ids, id => id > 1);
        Assert.Equal(-2606959012126976886L, writer.PathId(2));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RemapsOnlyLocalAvatarReferences(bool avatar)
    {
        using var stream = new MemoryStream();
        using var writer = new PrefabBundleWriter.RecordWriter(stream, avatar);
        PrefabBundleWriter.Reference(writer, 2);
        PrefabBundleWriter.Reference(writer, new PlayerReference(2, 1));
        PrefabBundleWriter.Reference(writer, 0);
        using var expected = new MemoryStream();
        using var bytes = new BinaryWriter(expected);
        bytes.Write(0);
        bytes.Write(avatar ? writer.PathId(2) : 2L);
        bytes.Write(1);
        bytes.Write(2L);
        bytes.Write(0);
        bytes.Write(0L);
        Assert.Equal(expected.ToArray(), stream.ToArray());
    }

    [Theory]
    [InlineData(BundleTarget.StandaloneWindows64)]
    [InlineData(BundleTarget.StandaloneLinux64)]
    public void WritesBothModesWithoutClosingDestination(BundleTarget target)
    {
        var scene = new SceneDocument();
        scene.CreateGameObject("Pivot");
        long Write(BundleCompression mode)
        {
            using var stream = new MemoryStream();
            PrefabBundleWriter.Write(stream, scene, "test-bundle", target, mode);
            Assert.True(stream.CanWrite);
            return stream.Length;
        }
        long raw = Write(BundleCompression.None);
        Assert.InRange(Write(BundleCompression.Lz4), 1, raw - 1);
    }

    [Fact]
    public void UnsupportedSceneContentMustNotBeSilentlyDropped()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Root");
        using var output = new MemoryStream();
        void Write() => PrefabBundleWriter.Write(output, scene, "root", BundleTarget.StandaloneLinux64);
        root.Tag = "Custom";
        Assert.Throws<NotSupportedException>(Write);
        root.Tag = "Untagged";
        root.StaticFlags = 1;
        Assert.Throws<NotSupportedException>(Write);
        root.StaticFlags = 0;
        root.CreateChild("Child").StaticFlags = 1;
        Assert.Throws<NotSupportedException>(Write);
        Assert.Empty(output.ToArray());
    }

    [Fact]
    public void RejectsPathsInAssetAndBundleNames()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("../Root");
        using var output = new MemoryStream();
        void Write(string name) => PrefabBundleWriter.Write(output, scene, name, BundleTarget.StandaloneLinux64);
        Assert.Throws<ArgumentException>(() => Write("root"));
        root.Name = "Root";
        Assert.Throws<ArgumentException>(() => Write("../root"));
        Assert.Equal(0, output.Length);
    }
}
