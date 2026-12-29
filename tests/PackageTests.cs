// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using Unilacrum;
using Xunit;

public class PackageTests
{
    [Fact]
    public void LargerPackageRequiresExplicitBoundOnBothEnds()
    {
        var scene = new SceneDocument();
        scene.AddNode("id", new string('x', ScenePackage.DefaultSceneLimit));
        using var bytes = new MemoryStream();
        Assert.Throws<InvalidDataException>(() => ScenePackage.Write(bytes, scene));
        Assert.Throws<ArgumentOutOfRangeException>(() => ScenePackage.Write(bytes, scene, int.MaxValue));
        ScenePackage.Write(bytes, scene, ScenePackage.LargeSceneLimit);
        bytes.Position = 0;
        Assert.Throws<InvalidDataException>(() => ScenePackage.Read(bytes));
        bytes.Position = 0;
        Assert.Throws<ArgumentOutOfRangeException>(() => ScenePackage.Read(bytes, 0));
        var copy = ScenePackage.Read(bytes, ScenePackage.LargeSceneLimit);
        Assert.Equal(ScenePackage.DefaultSceneLimit, copy.Nodes.Single().Name.Length);
        bytes.Position = 0;
        Assert.Single(ScenePackage.Read(bytes, ScenePackage.AvatarSceneLimit).Nodes);
        bytes.Position = 0;
        Assert.Single(ScenePackage.Read(bytes, ScenePackage.ExtendedAvatarSceneLimit).Nodes);
        Assert.Throws<ArgumentOutOfRangeException>(() => ScenePackage.Read(bytes, ScenePackage.ExtendedAvatarSceneLimit + 1));
    }

    [Theory]
    [InlineData("2019.4.40f1")]
    [InlineData("6000.0.67f1")]
    [InlineData("future")]
    public void RoundTrip(string version)
    {
        var scene = new SceneDocument { SourceUnityVersion = version };
        var node = scene.AddNode("lamp", "照明", "room");
        node.LocalPosition = new Vector3(1, 2, 3);
        node.LocalScale = new Vector3(-1, 0, 2);
        node.LocalRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1);
        scene.AddNode("room", "");
        using var output = new MemoryStream();
        ScenePackage.Write(output, scene);
        output.Position = 0;
        var copy = ScenePackage.Read(output);
        Assert.True(output.CanRead);
        Assert.Equal(version, copy.SourceUnityVersion);
        var lamp = copy.Nodes[0];
        Assert.Equal(node.Name, lamp.Name);
        Assert.Equal(node.ParentId, lamp.ParentId);
        Assert.Equal(node.LocalPosition, lamp.LocalPosition);
        Assert.Equal(node.LocalRotation, lamp.LocalRotation);
        Assert.Equal(node.LocalScale, lamp.LocalScale);
    }

    // Fixed protobuf bytes independent of the generated code. Field 99 = 42.
    private static MemoryStream Fixture(byte major, byte minor, byte[] scene)
    {
        var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            using (var m = zip.CreateEntry("manifest.pb").Open())
                m.Write([8, major, 16, minor, 26, 5, 115, 99, 101, 110, 101]);
            using (var s = zip.CreateEntry("scene.pb").Open()) s.Write(scene);
        }
        buffer.Position = 0;
        return buffer;
    }

    [Fact]
    public void EmptySceneRoundTrips()
    {
        using var stream = new MemoryStream();
        ScenePackage.Write(stream, new SceneDocument());
        stream.Position = 0;
        Assert.Empty(ScenePackage.Read(stream).Nodes);
    }

    [Fact]
    public void RejectsNonzeroChecksumForEmptyScene()
    {
        using var fixture = Fixture(1, 0, []);
        var bytes = fixture.ToArray();
        int directory = bytes.AsSpan().LastIndexOf("PK\x01\x02"u8);
        Assert.True(directory >= 0);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(directory + 16), 1);
        using var stream = new MemoryStream(bytes);
        Assert.Throws<InvalidDataException>(() => ScenePackage.Read(stream));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(ScenePackage.ExtendedAvatarSceneLimit + 1)]
    public void ChecksBothDeclaredAndActualEntryLengths(int length)
    {
        using var fixture = Fixture(1, 0, [10, 3, 10, 1, 97]);
        var bytes = fixture.ToArray();
        int directory = bytes.AsSpan().LastIndexOf("PK\x01\x02"u8);
        Assert.True(directory >= 0);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(directory + 24), length);
        using var stream = new MemoryStream(bytes);
        Assert.Throws<InvalidDataException>(() => ScenePackage.Read(stream, ScenePackage.ExtendedAvatarSceneLimit));
    }

    [Fact]
    public void PreservesNewMinorAndUnknownNodeFieldAcrossEdits()
    {
        using var input = Fixture(1, 7, [10, 6, 10, 1, 97, 152, 6, 42]);
        var doc = ScenePackage.Read(input);
        doc.Nodes[0].Name = "X";
        using var output = new MemoryStream();
        ScenePackage.Write(output, doc);
        output.Position = 0;
        using var zip = new ZipArchive(output);
        byte[] Entry(string name)
        {
            using var buffer = new MemoryStream();
            using var stream = zip.GetEntry(name).Open();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
        Assert.Equal(7, Entry("manifest.pb")[3]);
        Assert.Equal(new byte[] { 10, 9, 10, 1, 97, 18, 1, 88, 152, 6, 42 }, Entry("scene.pb"));
    }

    [Fact]
    public void MissingOptionalFieldsUseDefaults()
    {
        using var input = Fixture(1, 0, [10, 3, 10, 1, 97]);
        var node = Assert.Single(ScenePackage.Read(input).Nodes);
        Assert.Equal(Vector3.One, node.LocalScale);
        Assert.Equal(Quaternion.Identity, node.LocalRotation);
    }

    [Fact]
    public void RejectsIncompatibleOrMalformedData()
    {
        using var future = Fixture(2, 0, []);
        Assert.Throws<NotSupportedException>(() => ScenePackage.Read(future));
        using var malformed = Fixture(1, 0, [10, 0]);
        Assert.Throws<InvalidDataException>(() => ScenePackage.Read(malformed));
        using var broken = new MemoryStream([0]);
        Assert.Throws<InvalidDataException>(() => ScenePackage.Read(broken));
    }
}
