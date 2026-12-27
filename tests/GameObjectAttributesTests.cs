// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using Unilacrum;
using Unilacrum.Yaml;
using Xunit;

public class GameObjectAttributesTests
{
    private const string Legacy = """
        --- !u!1 &1
        GameObject:
          m_Name: Root
          m_Component:
          - 4: {fileID: 2}
        --- !u!4 &2
        Transform:
          m_GameObject: {fileID: 1}
          m_LocalPosition: {x: 0, y: 0, z: 0}
          m_LocalRotation: {x: 0, y: 0, z: 0, w: 1}
          m_LocalScale: {x: 1, y: 1, z: 1}
          m_Father: {fileID: 0}
          m_Children: []
        """;

    private static SceneDocument Import(string fields = "") =>
        SceneYaml.Import(UnityYamlFile.Parse(Legacy.Replace("  m_Name:", fields + "  m_Name:"))).Document;

    private static SceneDocument Package(SceneDocument scene, byte expectedMinor)
    {
        using var buffer = new MemoryStream();
        ScenePackage.Write(buffer, scene);
        buffer.Position = 0;
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Read, true))
        using (var manifest = zip.GetEntry("manifest.pb")!.Open())
        {
            var prefix = new byte[4];
            manifest.ReadExactly(prefix);
            Assert.Equal(8, prefix[0]);
            Assert.Equal(1, prefix[1]);
            if (expectedMinor == 0) Assert.Equal(26, prefix[2]); // default minor omitted
            else
            {
                Assert.Equal(16, prefix[2]);
                Assert.Equal(expectedMinor, prefix[3]);
            }
        }
        buffer.Position = 0;
        return ScenePackage.Read(buffer);
    }

    [Fact]
    public void LegacyAttributesHaveUnityDefaults()
    {
        var node = Package(Import(), 0).Nodes.Single();
        Assert.True(node.Active);
        Assert.Equal("Untagged", node.Tag);
        Assert.Equal(0, node.Layer);
        Assert.Equal(0u, node.StaticFlags);
    }

    [Theory]
    [InlineData("Room.unity", "-1", uint.MaxValue)]
    [InlineData("Room.prefab", "2147483651", 2147483651u)]
    [InlineData("Room.prefab", "-2147483648", 2147483648u)]
    public void PreservesMaskAndActiveSelf(string fileName, string mask, uint expected)
    {
        var scene = Import("  m_IsActive: 0\n  m_Layer: 31\n  m_TagString: 'a: #光'\n  m_StaticEditorFlags: " + mask + "\n");
        var child = scene.AddNode("child", "Child", scene.Nodes[0].Id);
        child.Tag = "Player";
        child.Layer = 5;
        child.StaticFlags = 6;
        var copy = Package(scene, 3);
        var file = SceneYaml.Export(copy, fileName)[0].Content!;
        var result = SceneYaml.Import(file);
        Assert.Empty(result.Omissions);
        var root = result.Document.Nodes[0];
        Assert.False(root.Active);
        Assert.Equal(31, root.Layer);
        Assert.Equal("a: #光", root.Tag);
        Assert.Equal(expected, root.StaticFlags);
        var restored = result.Document.Nodes[1];
        Assert.True(restored.Active);
        Assert.Equal(child.Layer, restored.Layer);
        Assert.Equal(child.StaticFlags, restored.StaticFlags);
        Assert.Equal(child.Tag, restored.Tag);
        root.Active = true;
        root.StaticFlags = 0;
        root.Tag = "Untagged";
        root.Layer = 0;
        var updated = Package(result.Document, 3).Nodes[0];
        Assert.True(updated.Active);
        Assert.Equal(0u, updated.StaticFlags);
        Assert.Equal("Untagged", updated.Tag);
        Assert.Equal(0, updated.Layer);
    }

    [Theory]
    [InlineData("m_IsActive: 2")]
    [InlineData("m_Layer: -1")]
    [InlineData("m_Layer: 32")]
    [InlineData("m_TagString: ''")]
    [InlineData("m_StaticEditorFlags: 4294967296")]
    [InlineData("m_StaticEditorFlags: -2147483649")]
    [InlineData("m_StaticEditorFlags: invalid")]
    [InlineData("m_Layer: 1\n  m_Layer: 2")]
    public void InvalidAttributesFailValidation(string field) =>
        Assert.Throws<InvalidDataException>(() => Import("  " + field + "\n"));
}
