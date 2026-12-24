using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;

public class PrefabBundleWriterTests
{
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
