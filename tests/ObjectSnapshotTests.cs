// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using Unilacrum;
using Xunit;

public class ObjectSnapshotTests
{
    [Fact]
    public void RoundTripsOrderedPropertiesReferencesAndCompiledData()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Root");
        byte[] program = [1, 0, 0xff, 0];
        root.AddSnapshot(new ObjectSnapshot("sample", "Source", [
            SnapshotField.Group("values", "vector", [
                SnapshotField.Scalar("data", "int", -1), SnapshotField.Scalar("data", "int", 7)
            ], "int"),
            SnapshotField.Group("empty", "vector", [], "float"),
            SnapshotField.Reference("none", "PPtr", ""),
            SnapshotField.Reference("ref", "PPtr", "mesh/body"),
            SnapshotField.Scalar("max", "uint64", ulong.MaxValue),
            SnapshotField.Scalar("single", "float", .25f),
            SnapshotField.Scalar("double", "double", 1.125d),
            SnapshotField.Scalar("enabled", "bool", true),
            SnapshotField.Scalar("name", "string", "灯"),
            SnapshotField.Scalar("program", "byte[]", program)
        ], "Example", "Sample.dll"));
        program[0] = 0;
        using var output = new MemoryStream();
        ScenePackage.Write(output, scene);
        output.Position = 0;
        using (var zip = new ZipArchive(output, ZipArchiveMode.Read, leaveOpen: true))
        using (var manifest = zip.GetEntry("manifest.pb")!.Open())
        {
            byte[] prefix = new byte[4];
            manifest.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 70 }, prefix);
        }
        output.Position = 0;
        var snapshot = ScenePackage.Read(output).Roots.Single().Snapshots["sample"];
        Assert.Equal(("Source", "Example", "Sample.dll"),
            (snapshot.TypeName, snapshot.TypeNamespace, snapshot.AssemblyName));
        Assert.Equal(new long[] { -1, 7 }, snapshot["values"].Children.Select(c => c.GetValue<long>()));
        Assert.True(snapshot["empty"].IsArray);
        Assert.Equal("float", snapshot["empty"].ElementType);
        Assert.Empty(snapshot["empty"].Children);
        Assert.True(snapshot["none"].IsReference);
        Assert.Equal("", snapshot["none"].GetValue<string>());
        Assert.Equal("mesh/body", snapshot["ref"].GetValue<string>());
        Assert.Equal(ulong.MaxValue, snapshot["max"].GetValue<ulong>());
        Assert.Equal(.25f, snapshot["single"].GetValue<float>());
        Assert.Equal(1.125d, snapshot["double"].GetValue<double>());
        Assert.True(snapshot["enabled"].GetValue<bool>());
        Assert.False(snapshot["name"].IsReference);
        Assert.Equal("灯", snapshot["name"].GetValue<string>());
        Assert.Equal(new byte[] { 1, 0, 0xff, 0 }, snapshot["program"].GetValue<ReadOnlyMemory<byte>>().ToArray());
        Assert.Throws<InvalidDataException>(() => snapshot["single"].GetValue<double>());
    }

    [Theory]
    [InlineData("Assembly-CSharp", "Assembly-CSharp.dll")]
    [InlineData("Example.Player", "Example.Player.dll")]
    [InlineData("Example.Plugin.dll", "Example.Plugin.dll")]
    public void PreservesMonoScriptSpellingSeparatelyFromAssemblyIdentity(string name, string file)
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Root");
        root.AddSnapshot(new ObjectSnapshot("script", "Sample", [], "Example", file, name));
        using var buffer = new MemoryStream();
        ScenePackage.Write(buffer, scene);
        buffer.Position = 0;
        var script = ScenePackage.Read(buffer).Roots.Single().Snapshots["script"];
        Assert.Equal(file, script.AssemblyName);
        Assert.Equal(name, script.MonoScriptAssemblyName);
        Assert.Throws<InvalidDataException>(() =>
            new ObjectSnapshot("script", "Sample", [], "Example", file, "Unknown.dll"));
    }

    [Fact]
    public void RejectsDuplicateKeysInvalidTypesAndExcessiveDepth()
    {
        var root = new SceneDocument().CreateGameObject("Root");
        var snapshot = new ObjectSnapshot("sample", "Example", []);
        root.AddSnapshot(snapshot);
        Assert.Throws<ArgumentException>(() => root.AddSnapshot(snapshot));
        Assert.Single(root.Snapshots);
        Assert.Throws<InvalidDataException>(() => new ObjectSnapshot(" ", "Example", []));
        Assert.Throws<InvalidDataException>(() => SnapshotField.Scalar("x", "", 1));
        Assert.Throws<ArgumentException>(() => SnapshotField.Scalar("x", "bad", new object()));
        var field = SnapshotField.Scalar("x", "int", 1);
        for (int i = 1; i < 64; i++) field = SnapshotField.Group("value", "Group", [field]);
        Assert.Throws<InvalidDataException>(() => SnapshotField.Group("value", "Group", [field]));
    }
}
