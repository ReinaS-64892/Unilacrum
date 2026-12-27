// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum;
using Unilacrum.Prefabs;
using Unilacrum.Yaml;
using Xunit;

public sealed class PrefabResolverTests : IDisposable
{
    const string BaseGuid = "abcdef0123456789abcdef0123456789";
    const string Variant = """
        --- !u!1001 &123
        PrefabInstance:
          m_Modification:
            m_TransformParent: {fileID: 0}
            m_Modifications:
            - target: {fileID: 80, guid: abcdef0123456789abcdef0123456789, type: 3}
              propertyPath: m_Name
              value: Changed
              objectReference: {fileID: 0}
          m_SourcePrefab: {fileID: 100100000, guid: abcdef0123456789abcdef0123456789, type: 3}
        """;

    readonly string project = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(project, true);

    void Write(string name, string guid, string yaml)
    {
        var dir = Directory.CreateDirectory(Path.Combine(project, "Assets"));
        var path = Path.Combine(dir.FullName, name + ".prefab");
        File.WriteAllText(path, yaml);
        File.WriteAllText(path + ".meta", "guid: " + guid);
    }

    void Base()
    {
        var scene = new SceneDocument();
        scene.AddNode("unity:80:81", "Original");
        scene.AddNode("unity:82:83", "Child", "unity:80:81");
        Write("Base", BaseGuid, SceneYaml.Export(scene, "Base.prefab").Single().Content!.Source);
    }

    UnityYamlFile Resolve(string yaml = Variant)
    {
        Write("Variant", "11111111111111111111111111111111", yaml);
        return new PrefabResolver(project).Flatten("Assets/Variant.prefab");
    }

    [Fact]
    public void ProjectsLocalLinksAndOverrides()
    {
        Base();
        var result = SceneYaml.Import(Resolve()).Document;
        Assert.Empty(result.PrefabInstances);
        Assert.Equal("Changed", result.Nodes.Single(n => n.Id == "unity:43:42").Name);
        Assert.Equal("unity:43:42", result.Nodes.Single(n => n.Name == "Child").ParentId);
    }

    [Fact]
    public void RefusesUnresolvedDependencies()
    {
        Assert.Throws<InvalidDataException>(() => Resolve());
        Write("Base", BaseGuid, Variant);
        Assert.Contains("Circular", Assert.Throws<InvalidDataException>(() => Resolve()).Message);
        Write("Duplicate", BaseGuid, Variant);
        Assert.Contains("ambiguous", Assert.Throws<InvalidDataException>(() => Resolve()).Message);
    }

    [Fact]
    public void RefusesUnsupportedChanges()
    {
        Base();
        Assert.Throws<NotSupportedException>(() => Resolve(Variant.Replace("m_Name", "futureField")));
        Assert.Throws<InvalidDataException>(() => Resolve(Variant.Replace("fileID: 80", "fileID: 99")));
    }
}
