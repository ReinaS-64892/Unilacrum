using System.Numerics;
using Unilacrum;
using Unilacrum.Yaml;
using Xunit;

public class SceneYamlTests
{
    private static SceneDocument Example(bool render = false)
    {
        var scene = new SceneDocument();
        var child = scene.AddNode("c", "光: \"Light\"\n⚡", "root");
        child.LocalPosition = new Vector3(1, -2.125f, 5);
        child.LocalScale = new Vector3(-1, .5f, 3);
        child.LocalRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, .48f);
        scene.AddNode("root", "Root");
        var second = scene.AddNode("d", "duplicate", "root");
        scene.AddNode("e", "duplicate", "root");
        if (render)
        {
            child.MeshId = second.MeshId = scene.AddMesh("triangle",
                [Vector3.Zero, Vector3.UnitY, Vector3.UnitX], [0, 1, 2]).Id;
            child.MaterialId = second.MaterialId = scene.AddMaterial("mat", new Vector3(.25f, .5f, 1)).Id;
        }
        return scene;
    }

    [Theory]
    [InlineData("Root.prefab")]
    [InlineData("Root.unity")]
    public void ImportExportWithSharedResources(string fileName)
    {
        var input = Example(true);
        var assets = SceneYaml.Export(input, fileName);
        Assert.Equal(3, assets.Count);
        var index = new ReferenceIndex(assets);
        Assert.Empty(index.Diagnostics);
        Assert.All(index.References, r => Assert.True(r.Status is ReferenceStatus.Resolved or
            ReferenceStatus.BuiltIn or ReferenceStatus.Null));
        var main = assets[0].Content;
        var rebuilt = YamlProtobuf.FromMessage(YamlProtobuf.ToMessage(main, false));
        var result = SceneYaml.Import(rebuilt, index);
        Assert.Empty(result.Diagnostics);
        var output = result.Document;
        Assert.Equal(input.Validate().Select(n => n.Name), output.Nodes.Select(n => n.Name));
        var child = output.Nodes[1];
        Assert.Equal(output.Nodes[0].Id, child.ParentId);
        Assert.Equal(input.Nodes[0].LocalRotation, child.LocalRotation);
        Assert.Equal(input.Nodes[0].LocalPosition, child.LocalPosition);
        Assert.Equal(input.Nodes[0].LocalScale, child.LocalScale);
        Assert.Equal(child.MeshId, output.Nodes[2].MeshId);
        Assert.Equal(child.MaterialId, output.Nodes[2].MaterialId);
        Assert.Single(output.Meshes);
        Assert.Single(output.Materials);
        Assert.Equal(input.Meshes["triangle"].Vertices, output.Meshes[child.MeshId].Vertices);
        Assert.Equal(input.Meshes["triangle"].Triangles, output.Meshes[child.MeshId].Triangles);
        Assert.Equal(input.Materials["mat"].BaseColor, output.Materials[child.MaterialId].BaseColor);
    }

    [Fact]
    public void UsesSceneRootsAndChildrenInsteadOfDocumentOrder()
    {
        var scene = Example();
        scene.AddNode("other", "second root");
        Assert.Throws<InvalidDataException>(() => SceneYaml.Export(scene, "A.prefab"));
        var file = SceneYaml.Export(scene, "A.unity")[0].Content;
        var wire = YamlProtobuf.ToMessage(file, false);
        var reversed = wire.Documents.Reverse().ToList();
        wire.Documents.Clear();
        wire.Documents.AddRange(reversed);
        var restored = SceneYaml.Import(YamlProtobuf.FromMessage(wire)).Document;
        Assert.Equal(scene.Validate().Select(n => n.Name), restored.Nodes.Select(n => n.Name));
    }

    [Fact]
    public void PreservesSignedLocalIdentitiesAndReadsLegacyComponentKeys()
    {
        var scene = new SceneDocument();
        scene.AddNode("unity:-9000000000000:42", "Root");
        var text = SceneYaml.Export(scene, "Root.prefab")[0].Content.Source.Replace("- component:", "- 4:");
        var imported = SceneYaml.Import(UnityYamlFile.Parse(text)).Document;
        Assert.Equal(scene.Nodes[0].Id, imported.Nodes.Single().Id);
        Assert.Equal(new long?[] { -9000000000000, 42 },
            SceneYaml.Export(imported, "Root.prefab")[0].Content.Documents.Select(d => d.FileId));
    }

    [Fact]
    public void RejectsBrokenLinksEvenWhenLossIsAllowed()
    {
        var file = SceneYaml.Export(Example(), "Root.prefab")[0].Content;
        var broken = file.Source.Replace("m_Father: {fileID: 0}", "m_Father: {fileID: 42}");
        Assert.Throws<InvalidDataException>(() => SceneYaml.Import(UnityYamlFile.Parse(broken), allowLoss: true));
        Assert.Throws<InvalidDataException>(() => SceneYaml.Import(UnityYamlFile.Parse("Material: {}")));
    }

    [Fact]
    public void MissingResourcesUseLinksWithoutOmissions()
    {
        var file = SceneYaml.Export(Example(true), "Root.prefab")[0].Content;
        var partial = SceneYaml.Import(file);
        Assert.Empty(partial.Diagnostics);
        Assert.Equal(2, partial.LinkedRenderers.Count);
        Assert.All(partial.LinkedRenderers.Values, reason => Assert.Equal(LinkReason.MeshReference, reason));
        Assert.Empty(partial.Document.Meshes);
        Assert.All(partial.Document.Nodes, n => Assert.Empty(n.MeshId));
        var output = SceneYaml.Export(partial.Document, "Root.prefab")[0].Content!;
        var retained = file.Documents.Where(d => d.ClassId is 33 or 23).ToArray();
        Assert.Equal(4, retained.Length);
        foreach (var doc in retained)
        {
            var restored = output.Documents.Single(d => d.FileId == doc.FileId);
            Assert.True(YamlProtobuf.SameStructure(YamlProtobuf.ToDocument(doc), YamlProtobuf.ToDocument(restored)));
        }
    }

    [Fact]
    public void UnknownComponentsAreRetainedInBothModes()
    {
        var scene = new SceneDocument();
        scene.AddNode("unity:10:11", "Root");
        var file = SceneYaml.Export(scene, "Root.prefab")[0].Content;
        var yaml = file.Source.Replace("  m_Layer:", "  - component: {fileID: 12}\n  m_Layer:") +
            "--- !u!114 &12\nMonoBehaviour:\n  m_GameObject: {fileID: 10}\n";
        var input = UnityYamlFile.Parse(yaml);
        foreach (var allow in new[] { false, true })
        {
            var result = SceneYaml.Import(input, allowLoss: allow);
            Assert.Empty(result.Omissions);
            var component = Assert.Single(result.Document.Nodes[0].Components);
            Assert.Equal(114, component.ClassId);
            Assert.Equal(12, component.FileId);
            Assert.Equal("MonoBehaviour", component.TypeName);
        }
    }
}
