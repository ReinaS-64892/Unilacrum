// SPDX-License-Identifier: AGPL-3.0-or-later
#nullable enable annotations
using System.Numerics;
using Unilacrum;
using Unilacrum.Yaml;
using Xunit;

public class SceneYamlTests
{
    private static SceneDocument Example(bool render = false, Vector3[]? normals = null,
        Vector4[]? tangents = null, Vector4[]? colors = null, Vector2[]? uv0 = null)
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
                [Vector3.Zero, Vector3.UnitY, Vector3.UnitX], [0, 1, 2], normals, tangents, colors, uv0).Id;
            child.MaterialId = second.MaterialId = scene.AddMaterial("mat", new Vector3(.25f, .5f, 1)).Id;
        }
        return scene;
    }

    [Fact]
    public void EmptyMeshRetainsRendererThroughYaml()
    {
        var scene = new SceneDocument();
        var node = scene.CreateGameObject("Empty");
        node.MeshId = scene.AddMesh("empty", [], []).Id;
        node.MaterialId = scene.AddMaterial("mat", Vector3.One).Id;
        var assets = SceneYaml.Export(scene, "Empty.prefab");
        var result = SceneYaml.Import(assets[0].Content, new ReferenceIndex(assets));
        Assert.Empty(result.Diagnostics);
        var mesh = result.Document.Meshes[Assert.Single(result.Document.Nodes).MeshId];
        Assert.Empty(mesh.Vertices);
        Assert.Equal(0, Assert.Single(mesh.SubMeshIndexCounts));
    }

    [Fact]
    public void OpaqueHdrMaterialSurvivesPrefabYaml()
    {
        var scene = new SceneDocument();
        var node = scene.CreateGameObject("Triangle");
        node.MeshId = scene.AddMesh("mesh", [Vector3.Zero, Vector3.UnitY, Vector3.UnitX], [0, 1, 2]).Id;
        var rgb = new Vector3(2, .5f, 1.25f);
        node.MaterialId = scene.AddHdrMaterial("bright", rgb).Id;
        var assets = SceneYaml.Export(scene, "Root.prefab");
        var result = SceneYaml.Import(assets[0].Content, new ReferenceIndex(assets));
        Assert.Empty(result.Diagnostics);
        Assert.Equal(rgb, Assert.Single(result.Document.Materials.Values).BaseColor);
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

    [Theory]
    [InlineData(false, 192)]
    [InlineData(true, 108)]
    public void ImportExportWithMeshAttributes(bool sparse, int dataSize)
    {
        var scene = Example(true,
            sparse ? null : [Vector3.UnitX, Vector3.UnitY, -Vector3.UnitZ],
            sparse ? null : [new Vector4(1, 0, 0, -1), new Vector4(0, 1, 0, 1), new Vector4(0, 0, 1, -1)],
            [new Vector4(.125f, .25f, .5f, .75f), new Vector4(0, 1, 0, 1), new Vector4(1, 0, 0, 0)],
            [new Vector2(-.25f, .75f), new Vector2(1.25f, 1.5f), new Vector2(.25f, 0)]);
        var mesh = scene.Meshes["triangle"];

        var assets = SceneYaml.Export(scene, "Root.prefab");
        Assert.Contains($"m_DataSize: {dataSize}\n", assets[1].Content!.Source);
        var result = SceneYaml.Import(assets[0].Content!, new ReferenceIndex(assets));
        Assert.Empty(result.LinkedRenderers);
        var restored = Assert.Single(result.Document.Meshes).Value;
        Assert.Equal(mesh.Vertices, restored.Vertices);
        Assert.Equal(mesh.Triangles, restored.Triangles);
        Assert.Equal(mesh.Normals, restored.Normals);
        Assert.Equal(mesh.Tangents, restored.Tangents);
        Assert.Equal(mesh.Colors, restored.Colors);
        Assert.Equal(mesh.UV0, restored.UV0);
    }

    [Theory]
    [InlineData(1, 12, 0)]
    [InlineData(0, 16, 0)]
    [InlineData(0, 12, 1)]
    public void UnsupportedMeshAttributeLayoutKeepsRendererLinks(int stream, int offset, int format)
    {
        var scene = Example(true, uv0: [Vector2.Zero, Vector2.UnitY, Vector2.UnitX]);

        var assets = SceneYaml.Export(scene, "Root.prefab").ToArray();
        var original = assets[1];
        var yaml = original.Content!.Source.Replace("stream: 0\n      offset: 12\n      format: 0\n",
            $"stream: {stream}\n      offset: {offset}\n      format: {format}\n");
        Assert.NotEqual(original.Content.Source, yaml);
        assets[1] = new UnityAsset(original.Path, UnityYamlFile.Parse(yaml), original.Metadata);
        var result = SceneYaml.Import(assets[0].Content!, new ReferenceIndex(assets));
        Assert.Empty(result.Document.Meshes);
        Assert.Equal(2, result.LinkedRenderers.Count);
        Assert.All(result.LinkedRenderers.Values, reason => Assert.Equal(LinkReason.MeshFormat, reason));
    }

    private static SceneDocument ExampleSubMeshes()
    {
        var scene = Example();
        var mesh = scene.AddMesh("parts",
            [Vector3.Zero, Vector3.UnitX, Vector3.UnitY, new(10, 0, 0), new(12, 0, 0), new(10, 2, 0), new(50, 50, 50)],
            [0, 1, 2, 3, 4, 5, 3, 5, 4], normals: null, tangents: null, colors: null, uv0: null,
            subMeshIndexCounts: [3, 0, 6], additionalUVs: new Dictionary<int, IReadOnlyList<Vector2>>
            {
                [1] = [new(1, 0), new(2, 0), new(3, 0), new(4, 0), new(5, 0), new(6, 0), new(7, 0)],
                [7] = [new(0, -1), new(0, -2), new(0, -3), new(0, -4), new(0, -5), new(0, -6), new(0, -7)]
            });
        var red = scene.AddMaterial("red", Vector3.UnitX);
        var green = scene.AddMaterial("green", Vector3.UnitY);
        var child = scene.Nodes.Single(node => node.Id == "c");
        var second = scene.Nodes.Single(node => node.Id == "d");
        child.MeshId = second.MeshId = mesh.Id;
        child.SetMaterials([red.Id, green.Id, red.Id]);
        second.SetMaterials([green.Id, red.Id, green.Id]);
        return scene;
    }

    [Fact]
    public void ImportExportWithSubMeshesOrderedMaterialsAndSparseUvs()
    {
        var scene = ExampleSubMeshes();
        var assets = SceneYaml.Export(scene, "Root.prefab");
        Assert.Equal(4, assets.Count);
        var meshYaml = assets[1].Content!.Source;
        Assert.Contains("firstByte: 6\n    indexCount: 0\n    topology: 0\n    baseVertex: 0\n    firstVertex: 0\n    vertexCount: 0\n" +
            "    localAABB:\n      m_Center: {x: 0, y: 0, z: 0}\n      m_Extent: {x: 0, y: 0, z: 0}", meshYaml);
        Assert.Contains("firstByte: 6\n    indexCount: 6\n    topology: 0\n    baseVertex: 0\n    firstVertex: 3\n    vertexCount: 3\n" +
            "    localAABB:\n      m_Center: {x: 11, y: 1, z: 0}\n      m_Extent: {x: 1, y: 1, z: 0}", meshYaml);
        Assert.Contains("m_DataSize: 196\n", meshYaml);

        var result = SceneYaml.Import(assets[0].Content!, new ReferenceIndex(assets));
        Assert.Empty(result.LinkedRenderers);
        var output = result.Document;
        var originalMesh = scene.Meshes["parts"];
        var restored = Assert.Single(output.Meshes).Value;
        Assert.Equal(originalMesh.Vertices, restored.Vertices);
        Assert.Equal(originalMesh.Triangles, restored.Triangles);
        Assert.Equal(originalMesh.SubMeshIndexCounts, restored.SubMeshIndexCounts);
        for (int channel = 0; channel < 8; channel++)
            Assert.Equal(originalMesh.GetUVs(channel), restored.GetUVs(channel));
        Assert.Equal(2, output.Materials.Count);
        Assert.Equal(new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitX },
            output.Nodes[1].MaterialIds.Select(id => output.Materials[id].BaseColor));
        Assert.Equal(new[] { Vector3.UnitY, Vector3.UnitX, Vector3.UnitY },
            output.Nodes[2].MaterialIds.Select(id => output.Materials[id].BaseColor));
        Assert.Equal(restored.Id, output.Nodes[1].MeshId);
        Assert.Equal(restored.Id, output.Nodes[2].MeshId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  - {fileID: 0}\n")]
    public void UnsupportedMaterialSlotsKeepRendererLinks(string replacement)
    {
        var assets = SceneYaml.Export(ExampleSubMeshes(), "Root.prefab");
        var source = assets[0].Content!.Source;
        var slot = source.Split('\n').First(line => line.StartsWith("  - {fileID: 2100000,", StringComparison.Ordinal));
        var file = UnityYamlFile.Parse(source.Replace(slot + "\n", replacement));
        var result = SceneYaml.Import(file, new ReferenceIndex(assets));
        Assert.Equal(2, result.LinkedRenderers.Count);
        Assert.All(result.LinkedRenderers.Values, reason => Assert.Equal(LinkReason.MultipleOrNoMaterials, reason));
        Assert.Empty(result.Document.Meshes);
        Assert.Empty(result.Document.Materials);
        var output = SceneYaml.Export(result.Document, "Root.prefab")[0].Content!;
        foreach (var renderer in file.Documents.Where(doc => doc.ClassId == 23))
        {
            var restored = output.Documents.Single(doc => doc.FileId == renderer.FileId);
            Assert.True(YamlProtobuf.SameStructure(YamlProtobuf.ToDocument(renderer), YamlProtobuf.ToDocument(restored)));
        }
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
