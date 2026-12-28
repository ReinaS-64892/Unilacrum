// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using Unilacrum;
using Unilacrum.Yaml;
using static Unilacrum.ComponentValue;
using Xunit;

public class ComponentTests
{
    [Fact]
    public void IndexedFieldsFollowScalarEditsAndPreserveDuplicateKeys()
    {
        var values = Sequence(Enumerable.Range(0, 40).Select(i => Text(i.ToString())).ToArray());
        var map = Mapping(("first", values), ("next", Text("a")), ("next", Text("b")));
        Assert.Null(map.FieldOrDefault("absent"));
        Assert.Equal("39", map["first"][39].Scalar);
        Assert.Throws<InvalidOperationException>(() => map.FieldOrDefault("next"));
        Assert.Equal(new[] { "a", "b" }, map.Values("next").Select(v => v.Scalar));
        map.Entries.Last().Key.Scalar = "last";
        Assert.Equal("a", map["next"].Scalar);
        Assert.Equal("b", map["last"].Scalar);
    }

    private static SceneDocument Package(SceneDocument scene)
    {
        using var stream = new MemoryStream();
        ScenePackage.Write(stream, scene);
        stream.Position = 0;
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, true))
        using (var manifest = zip.GetEntry("manifest.pb")!.Open())
        {
            var version = new byte[4];
            manifest.ReadExactly(version);
            Assert.Equal(new byte[] { 8, 1, 16, 2 }, version);
        }
        stream.Position = 0;
        return ScenePackage.Read(stream);
    }

    [Theory]
    [InlineData("Example.prefab")]
    [InlineData("Example.unity")]
    public void FutureComponentAndScriptSurviveEditing(string name)
    {
        var scene = new SceneDocument();
        scene.AddNode("unity:1:2", "parent");
        scene.AddNode("unity:3:4", "child", "unity:1:2");
        var text = SceneYaml.Export(scene, name)[0].Content!.Source
            .Replace("- component: {fileID: 2}", "- 4: {fileID: 2}\n  - 114: {fileID: -5}")
            .Replace("- component: {fileID: 4}", "- component: {fileID: 4}\n  - component: {fileID: 100000}");
        var file = UnityYamlFile.Parse(text + """
            --- !u!20261215 &100000
            FutureType:
              m_GameObject: {fileID: 3}
              values:
              - duplicate: 00123
                duplicate: '00123'
                text: !custom "a:b"
              back: {fileID: -5}
            --- !u!114 &-5
            MonoBehaviour:
              m_GameObject: {fileID: 1}
              m_Script: {fileID: 11500000, guid: 1234567890abcdef1234567890abcdef, type: 3}
              points: [{target: {fileID: 100000}}, {target: {fileID: 0}}]
            """);
        var model = Package(SceneYaml.Import(file).Document);
        var script = model.Nodes[0].Components.Single();
        Assert.Equal("100000", script.Properties["points"][0]["target"]["fileID"].Scalar);
        Assert.Equal("1234567890abcdef1234567890abcdef", script.ScriptReference!["guid"].Scalar);
        var item = model.Nodes[1].Components[0].Properties["values"][0];
        Assert.Equal(new[] { "00123", "00123" }, item.Values("duplicate").Select(v => v.Scalar));
        Assert.Equal("!custom", item["text"].Tag);
        item.Values("duplicate").Last().Scalar = "光: edit";
        var output = SceneYaml.Export(Package(model), name)[0].Content!;
        var copy = SceneYaml.Import(output).Document;
        Assert.True(YamlProtobuf.SameStructure(YamlProtobuf.ToDocument(file.Documents.Last()),
            copy.Nodes[0].Components.Single().ToDocument()));
        var future = copy.Nodes[1].Components.Single();
        Assert.Equal(20261215, future.ClassId);
        Assert.Equal("-5", future.Properties["back"]["fileID"].Scalar);
        Assert.Equal("!custom", future.Properties["values"][0]["text"].Tag);
        Assert.Equal(new[] { "00123", "光: edit" },
            future.Properties["values"][0].Values("duplicate").Select(v => v.Scalar));
    }

    [Fact]
    public void CreateWithoutUnityAndReserveComponentIdentities()
    {
        var scene = new SceneDocument();
        var node = scene.AddNode("new", "Root");
        node.AddComponent(114, 100000, "MonoBehaviour",
            ("m_Script", Reference(11500000, new string('a', 32))),
            ("nested", Sequence(Mapping(("link", Reference(long.MaxValue))), Text("02"))));
        node.AddComponent(114, long.MaxValue, "MonoBehaviour", ("other", Reference(100000)));
        var copy = Package(scene);
        var file = SceneYaml.Export(copy, "New.unity")[0].Content!;
        var result = SceneYaml.Import(file).Document.Nodes.Single();
        Assert.Equal(new long[] { 100000, long.MaxValue }, result.Components.Select(c => c.FileId));
        Assert.Equal("02", result.Components[0].Properties["nested"][1].Scalar);
        Assert.Equal(long.MaxValue.ToString(), result.Components[0].Properties["nested"][0]["link"]["fileID"].Scalar);
        Assert.Equal("0", copy.Nodes[0].Components[0].Properties["m_GameObject"]["fileID"].Scalar);
        Assert.Equal(file.Documents[0].FileId.ToString(), result.Components[1].Properties["m_GameObject"]["fileID"].Scalar);
    }

    [Fact]
    public void RejectsConflictsAndMalformedTrees()
    {
        var scene = new SceneDocument();
        var node = scene.AddNode("unity:1:2", "Root");
        var c = node.AddComponent(114, 3, "MonoBehaviour");
        var doc = c.ToDocument();
        doc.Nodes[0].Mapping = uint.MaxValue;
        Assert.Throws<InvalidDataException>(() => node.AddComponent(doc));
        c.Properties["m_GameObject"]["fileID"].Scalar = "2";
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        c.Properties["m_GameObject"]["fileID"].Scalar = "1";
        node.AddComponent(95, 2, "Animator");
        Assert.Throws<InvalidDataException>(() => scene.Validate());
    }
}
