// SPDX-License-Identifier: AGPL-3.0-or-later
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
    [InlineData(true)]
    [InlineData(false)]
    public void LocalPreloadIdsUseSignedDiskOrderWithoutRemappingTwice(bool avatar)
    {
        using var stream = new MemoryStream();
        using var writer = new PrefabBundleWriter.RecordWriter(stream, avatar);
        writer.WriteLocalPreloads(2, 57);
        using var expected = new MemoryStream();
        using var bytes = new BinaryWriter(expected);
        foreach (long id in Enumerable.Range(2, 57).Select(i => writer.PathId(i)).Order())
        {
            bytes.Write(0);
            bytes.Write(id);
        }
        Assert.Equal(expected.ToArray(), stream.ToArray());
    }

    [Fact]
    public void AvatarPayloadGroupsScriptsWithoutReorderingTheObjectTable()
    {
        (int, short)[] types = [(1, -1), (142, -1), (115, -1), (114, 0)];
        PrefabBundleWriter.RecordInfo[] records = [
            new(2, 0, 64, 17), new(5, 2, 16, 16), new(1, 1, 0, 13),
            new(4, 2, 32, 12), new(6, 3, 48, 9)
        ];
        var layout = new PrefabBundleWriter.AvatarLayout(records, types, firstScript: 4, scriptCount: 2);
        Assert.Equal(new[] { 1, 3, 0, 2, 4 }, layout.Order);
        Assert.Equal(new long[] { 32, 0, 64, 16, 80 }, layout.Offsets);
        Assert.Equal(new[] { 2, 0, 1, 3 }, layout.Types);
        Assert.Equal(new[] { 1, 2, 0, 3 }, layout.TypeIndices);
        Assert.Equal(new[] { 1, 0 }, layout.Scripts);
        Assert.Equal(new short[] { 1, 0 }, layout.ScriptIndices);
        Assert.Equal(new long[] { 2, 5, 1, 4, 6 }, records.Select(r => r.Path));
    }

    [Theory]
    [InlineData(BundleTarget.StandaloneWindows64, 19)]
    [InlineData(BundleTarget.StandaloneLinux64, 24)]
    [InlineData(BundleTarget.Android, 13)]
    [InlineData(BundleTarget.iOS, 9)]
    public void WritesBothModesWithoutClosingDestination(BundleTarget target, int platform)
    {
        var scene = new SceneDocument();
        scene.CreateGameObject("Pivot");
        long Write(BundleCompression mode)
        {
            using var stream = new MemoryStream();
            PrefabBundleWriter.Write(stream, scene, "test-bundle", target, mode);
            Assert.True(stream.CanWrite);
            if (mode == BundleCompression.None)
            {
                var bytes = stream.ToArray();
                var version = System.Text.Encoding.ASCII.GetBytes(PrefabPlan.Version + "\0");
                int index = bytes.AsSpan().LastIndexOf(version);
                Assert.True(index > 0);
                Assert.Equal(platform, BitConverter.ToInt32(bytes, index + version.Length));
            }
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
