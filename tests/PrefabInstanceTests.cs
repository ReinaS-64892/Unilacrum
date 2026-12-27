// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using Unilacrum;
using Unilacrum.Yaml;
using static Unilacrum.ComponentValue;
using Xunit;

public class PrefabInstanceTests
{
    const string Guid = "abcdef0123456789abcdef0123456789";
    const string Source = """
        --- !u!1001 &-6
        PrefabInstance:
          m_Modification:
            m_TransformParent: {fileID: 0}
            m_Modifications:
            - target: {fileID: 80, guid: abcdef0123456789abcdef0123456789, type: 3}
              propertyPath: m_Name
              value: sample
              objectReference: {fileID: 0}
            - target: {fileID: 81, guid: abcdef0123456789abcdef0123456789, type: 3}
              propertyPath: field.Array.data[0]
              value:
              objectReference: {fileID: 9}
            m_RemovedComponents:
            - {fileID: 33, guid: abcdef0123456789abcdef0123456789, type: 3}
            m_RemovedGameObjects:
            - {fileID: 55, guid: abcdef0123456789abcdef0123456789, type: 3}
            m_AddedComponents:
            - targetCorrespondingSourceObject: {fileID: 80, guid: abcdef0123456789abcdef0123456789, type: 3}
              insertIndex: -1
              addedObject: {fileID: 9}
          m_SourcePrefab: {fileID: 100100000, guid: abcdef0123456789abcdef0123456789, type: 3}
          future: [a, b]
        --- !u!1 &12 stripped
        GameObject:
          m_CorrespondingSourceObject: {fileID: 80, guid: abcdef0123456789abcdef0123456789, type: 3}
          m_PrefabInstance: {fileID: -6}
        --- !u!114 &9
        MonoBehaviour:
          m_GameObject: {fileID: 12}
          custom: 001
        """;

    static SceneDocument Package(SceneDocument input)
    {
        using var buffer = new MemoryStream();
        ScenePackage.Write(buffer, input);
        buffer.Position = 0;
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Read, true))
        using (var manifest = zip.GetEntry("manifest.pb")!.Open())
        {
            var prefix = new byte[4];
            manifest.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 4 }, prefix);
        }
        buffer.Position = 0;
        return ScenePackage.Read(buffer);
    }

    [Fact]
    public void VariantPreservesReferencesAndEditableOverridesWithoutLoadingBase()
    {
        var result = SceneYaml.Import(UnityYamlFile.Parse(Source));
        Assert.Empty(result.Omissions);
        var model = Package(result.Document);
        Assert.Empty(model.Nodes);
        var prefab = Assert.Single(model.PrefabInstances);
        Assert.Equal(-6, prefab.FileId);
        Assert.Equal(Guid, prefab.SourceGuid);
        Assert.Single(prefab.RemovedComponents);
        Assert.Single(prefab.RemovedGameObjects);
        Assert.Single(prefab.AddedComponents);
        Assert.True(Assert.Single(prefab.Stripped).Stripped);
        prefab.Overrides.First()["value"].Scalar = "光: after";
        prefab.ComponentDocuments.Single().Properties["custom"].Scalar = "007";
        var copy = SceneYaml.Export(Package(model), "Test.prefab")[0].Content!;
        var restored = Assert.Single(SceneYaml.Import(copy).Document.PrefabInstances);
        Assert.Equal("光: after", restored.Overrides.First()["value"].Scalar);
        Assert.Equal("9", restored.Overrides.Last()["objectReference"]["fileID"].Scalar);
        Assert.Equal("b", restored.Properties["future"][1].Scalar);
        Assert.Equal("007", restored.ComponentDocuments.Single().Properties["custom"].Scalar);
    }

    [Fact]
    public void CreatesLinkedSceneWithoutSourceYaml()
    {
        var scene = new SceneDocument { AssetGuid = new string('b', 32) };
        scene.AddPrefabInstance(100000, Guid, Mapping(("target", Reference(20, Guid)),
            ("propertyPath", Text("m_Name")), ("value", Text("Created")), ("objectReference", Reference(0))));
        scene.AddNode("new", "Root");
        var file = SceneYaml.Export(Package(scene), "Room.unity")[0];
        Assert.Equal(scene.AssetGuid, file.Guid);
        var model = SceneYaml.Import(file.Content!).Document;
        var instance = Assert.Single(model.PrefabInstances);
        Assert.Equal(1u, instance.SiblingIndex);
        Assert.Equal("Created", instance.Overrides.Single()["value"].Scalar);
        Assert.Equal(100000, instance.HierarchyLink);
        Assert.Throws<InvalidDataException>(() => SceneYaml.Export(scene, "Two.prefab"));
    }

    [Fact]
    public void AuthorsNestedInstanceBetweenOrdinaryChildren()
    {
        var scene = new SceneDocument();
        var root = scene.AddNode("unity:1:2", "Container");
        scene.AddNode("left", "Left", root.Id);
        scene.AddNode("right", "Right", root.Id);
        scene.AddNestedPrefab(-6, Guid, 120, 100000, 2, 1);
        var file = SceneYaml.Export(Package(scene), "Container.prefab")[0].Content!;
        var result = SceneYaml.Import(file).Document;
        var nested = Assert.Single(result.PrefabInstances);
        Assert.Equal(2, nested.ParentFileId);
        Assert.Equal(100000, nested.HierarchyLink);
        Assert.Equal(1u, nested.SiblingIndex);
        Assert.Equal(4, nested.Stripped.Single().ClassId);
        Assert.Equal(new[] { "Container", "Left", "Right" }, result.Nodes.Select(n => n.Name));
    }

    [Fact]
    public void MixedRootsRetainOrderAndIdentity()
    {
        var scene = new SceneDocument();
        scene.AddNode("unity:1:2", "First");
        scene.AddNode("unity:3:4", "Last");
        var original = SceneYaml.Export(scene, "Scene.unity")[0].Content!.Source
            .Replace("  - {fileID: 4}", "  - {fileID: -6}\n  - {fileID: 4}") + Source;
        var document = SceneYaml.Import(UnityYamlFile.Parse(original)).Document;
        var restored = SceneYaml.Export(Package(document), "Copy.unity")[0].Content!;
        var instance = Assert.Single(SceneYaml.Import(restored).Document.PrefabInstances);
        Assert.Equal(1u, instance.SiblingIndex);
        Assert.Equal(-6, instance.HierarchyLink);
    }

    [Theory]
    [InlineData("m_PrefabInstance: {fileID: -6}", "m_PrefabInstance: {fileID: 5}")]
    [InlineData("addedObject: {fileID: 9}", "addedObject: {fileID: 7}")]
    [InlineData("m_GameObject: {fileID: 12}", "m_GameObject: {fileID: 13}")]
    [InlineData("m_TransformParent: {fileID: 0}", "m_TransformParent: {fileID: -6}")]
    [InlineData("m_TransformParent: {fileID: 0}", "m_TransformParent: {fileID: 42}")]
    [InlineData("m_SourcePrefab:", "wrong:")]
    public void RejectsBrokenLinksEvenWithLossEnabled(string before, string after)
    {
        var file = UnityYamlFile.Parse(Source.Replace(before, after));
        Assert.Throws<InvalidDataException>(() => SceneYaml.Import(file, allowLoss: true));
    }

    [Fact]
    public void PreventsSelfInstantiationAndIdentityCollision()
    {
        var scene = new SceneDocument { AssetGuid = Guid };
        scene.AddPrefabInstance(-10, Guid);
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        scene.AssetGuid = "";
        scene.AddNode("unity:-10:2", "Child");
        Assert.Throws<InvalidDataException>(() => scene.Validate());
    }
}
