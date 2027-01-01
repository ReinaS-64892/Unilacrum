// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum;
using Unilacrum.Importers;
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
    public void FollowsLinkedPackagesWithoutRevisitingParentsOrHidingDuplicates()
    {
        if (OperatingSystem.IsWindows()) return;
        Base();
        string shared = Path.Combine(project, "Shared");
        Directory.Move(Path.Combine(project, "Assets"), shared);
        var packages = Directory.CreateDirectory(Path.Combine(project, "Packages"));
        Directory.CreateSymbolicLink(Path.Combine(packages.FullName, "first"), "../Shared");
        Directory.CreateSymbolicLink(Path.Combine(shared, "back"), packages.FullName);
        Directory.CreateSymbolicLink(Path.Combine(shared, "parent"), "..");
        Assert.Empty(SceneYaml.Import(Resolve()).Document.PrefabInstances);
        Directory.CreateSymbolicLink(Path.Combine(packages.FullName, "second"), "../Shared");
        Assert.Contains("ambiguous", Assert.Throws<InvalidDataException>(() => Resolve()).Message);
    }

    [Fact]
    public void ProjectFiltersUseTheVisibleLinkName()
    {
        if (OperatingSystem.IsWindows()) return;
        var assets = Directory.CreateDirectory(Path.Combine(project, "Assets"));
        var external = Directory.CreateDirectory(Path.Combine(project, ".hidden~"));
        foreach (string name in new[] { "item.txt", "item.txt.meta", ".hidden", ".hidden.meta",
            "a.tmp", "a.TMP.meta", "backup~", "backup~.meta" })
            File.WriteAllText(Path.Combine(external.FullName, name), "test");
        foreach (string name in new[] { "Visible.tmp", "cvs", "CVS", ".hidden", "backup~" })
            Directory.CreateSymbolicLink(Path.Combine(assets.FullName, name), external.FullName);
        Assert.Equal(new[] { "Visible.tmp/item.txt", "Visible.tmp/item.txt.meta" },
            ProjectFiles.Assets(assets.FullName).Select(file => Path.GetRelativePath(assets.FullName, file)).Order());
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

    sealed class Layers(string extension = ".layers", string guid = BaseGuid) : IPrefabImporter
    {
        public IReadOnlyCollection<string> Extensions => [extension];
        public int Calls { get; private set; }

        public void Import(PrefabImportContext context, Stream destination)
        {
            Assert.True(Path.IsPathFullyQualified(context.SourcePath));
            Assert.Equal(BaseGuid, context.AssetGuid);
            Calls++;
            var scene = new SceneDocument { AssetGuid = guid };
            var root = scene.AddNode("unity:80:81", File.ReadAllText(context.SourcePath));
            root.AddComponent(114, 84, "MonoBehaviour",
                ("m_Script", ComponentValue.Reference(11500000, "22222222222222222222222222222222")),
                ("target", ComponentValue.Mapping(("texture", ComponentValue.Reference(0)))),
                ("slots", ComponentValue.Sequence(ComponentValue.Reference(2800000, "33333333333333333333333333333333"))));
            scene.AddNode("unity:82:83", "Child", "unity:80:81");
            ScenePackage.Write(destination, scene);
        }
    }

    [Fact]
    public void ImportsOnlyRegisteredTemplatesAndAppliesOverridesPerInstance()
    {
        Write("Variant", "11111111111111111111111111111111", Variant + "\n" +
            Variant.Replace("&123", "&1001").Replace("Changed", "Other"));
        var source = Path.Combine(project, "Assets", "Source.LAYERS");
        File.WriteAllText(source, "Original");
        File.WriteAllText(source + ".meta", "guid: " + BaseGuid);
        Assert.Throws<InvalidDataException>(() => new PrefabResolver(project).Flatten("Assets/Variant.prefab"));
        var importer = new Layers();
        var resolver = new PrefabResolver(project, importer);
        var result = SceneYaml.Import(resolver.Flatten("Assets/Variant.prefab")).Document;
        Assert.Equal(1, importer.Calls);
        Assert.Equal(new[] { "Changed", "Other" }, result.Roots.Select(n => n.Name).Order());
        Assert.All(result.Roots, root => Assert.Equal("Child", root.Children.Single().Name));
        Assert.Equal("Original", File.ReadAllText(source));
    }

    [Fact]
    public void BindsAndClearsExternalReferencesOnImportedComponents()
    {
        const string texture = "44444444444444444444444444444444";
        var bind = Variant.Replace("fileID: 80", "fileID: 84").Replace("m_Name", "target.texture")
            .Replace("value: Changed", "value: ").Replace("objectReference: {fileID: 0}",
                $"objectReference: {{fileID: 2800000, guid: {texture}, type: 3}}");
        var clear = Variant.Replace("fileID: 80", "fileID: 84").Replace("m_Name", "slots.Array.data[0]")
            .Replace("value: Changed", "value: ");
        Write("Variant", "11111111111111111111111111111111", bind + "\n" + clear.Replace("&123", "&1001"));
        var source = Path.Combine(project, "Assets", "Source.layers");
        File.WriteAllText(source, "Original");
        File.WriteAllText(source + ".meta", "guid: " + BaseGuid);
        var resolver = new PrefabResolver(project, new Layers());
        var result = SceneYaml.Import(resolver.Flatten("Assets/Variant.prefab")).Document;
        var components = result.Roots.Select(n => n.Components.Single().Properties).ToList();
        var bound = components.Single(c => c["target"]["texture"]["fileID"].Scalar != "0");
        Assert.Equal(texture, bound["target"]["texture"]["guid"].Scalar);
        Assert.Equal("2800000", bound["slots"][0]["fileID"].Scalar);
        var cleared = components.Single(c => c["target"]["texture"]["fileID"].Scalar == "0");
        Assert.Equal("0", cleared["slots"][0]["fileID"].Scalar);
        Assert.Empty(cleared["slots"][0].Values("guid"));
    }

    [Fact]
    public void RejectsConflictingImportersAndMismatchedTemplates()
    {
        Assert.Throws<ArgumentException>(() => new PrefabImporters(new Layers(), new Layers(".LAYERS")));
        Assert.Throws<ArgumentException>(() => new PrefabImporters(new Layers(".prefab")));
        Assert.Throws<ArgumentException>(() => new PrefabImporters(new Layers(".FBX")));
        var importers = new PrefabImporters(new Layers(guid: "11111111111111111111111111111111"));
        var source = Path.Combine(project, "Source.layers");
        File.WriteAllText(source, "Original");
        Assert.Throws<ArgumentException>(() => importers.Import(source, new string('0', 32)));
        Assert.Throws<InvalidDataException>(() => importers.Import(source, BaseGuid));
        Assert.Throws<NotSupportedException>(() => importers.Import("other.xyz", BaseGuid));
    }

    sealed class Malformed(string id) : IPrefabImporter
    {
        public IReadOnlyCollection<string> Extensions => [".broken"];
        public void Import(PrefabImportContext context, Stream destination)
        {
            var scene = new SceneDocument { AssetGuid = context.AssetGuid };
            scene.AddNode("unity:1:2", "Root");
            scene.AddNode(id, "Child", "unity:1:2");
            ScenePackage.Write(destination, scene);
        }
    }

    [Theory]
    [InlineData("anonymous")]
    [InlineData("unity:3:0")]
    [InlineData("unity:2:3")]
    public void RejectsMissingOrCollidingSourceIds(string childId)
    {
        var importers = new PrefabImporters(new Malformed(childId));
        Assert.Throws<InvalidDataException>(() => importers.Import("source.broken", BaseGuid));
    }
}
