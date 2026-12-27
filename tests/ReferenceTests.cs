// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum.Yaml;
using Xunit;

public class ReferenceTests
{
    const string GuidA = "abcdef1234567890abcdef1234567890";
    const string GuidB = "0123456789abcdef0123456789abcdef";
    static UnityYamlFile Meta(string guid) => UnityYamlFile.Parse($"fileFormatVersion: 2\nguid: {guid}\n");

    [Fact]
    public void ResolvesForwardCyclicAndCrossFileReferencesWithoutConfusingIdenticalIds()
    {
        var a = new UnityAsset("a.prefab", UnityYamlFile.Parse("""
            %YAML 1.1
            %TAG !u! tag:unity3d.com,2011:
            --- !u!1 &1
            GameObject:
              m_Component:
              - component: {fileID: -2}
              external:
                type: 2
                guid: 0123456789ABCDEF0123456789ABCDEF
                fileID: -2
              ignore: "{fileID: 123}"
              notRef: {fileID: 2, label: test}
            --- !u!4 &-2
            Transform:
              m_GameObject: {fileID: 1}
            """), Meta(GuidA));
        var b = new UnityAsset("b.asset", UnityYamlFile.Parse("--- !u!114 &-2\nMonoBehaviour: {}"), Meta(GuidB));
        var index = new ReferenceIndex([a, b]);
        Assert.Empty(index.Diagnostics);
        Assert.Equal(3, index.References.Count);
        Assert.All(index.References, r => Assert.Equal(ReferenceStatus.Resolved, r.Status));
        var local = Assert.Single(index.Incoming(a.Path, -2));
        Assert.Equal("$.GameObject.m_Component[0].component", local.PropertyPath);
        Assert.Equal(6, local.Line);
        Assert.Equal(1, local.SourceFileId);
        Assert.Same(a.Find(-2), local.TargetDocument);
        var external = Assert.Single(index.Incoming(b.Path, -2));
        Assert.Equal(GuidB, external.Guid);
        Assert.Equal(2, external.Type);
        Assert.Same(b.Find(-2), external.TargetDocument);
        Assert.Same(a, Assert.Single(index.FindAssets(GuidA.ToUpperInvariant())));
    }

    [Theory]
    [InlineData("fileID: 0", ReferenceStatus.Null)]
    [InlineData("fileID: 12", ReferenceStatus.MissingFileId)]
    [InlineData("fileID: 9, guid: " + GuidB, ReferenceStatus.MissingGuid)]
    [InlineData("fileID: 9, guid: " + GuidA, ReferenceStatus.MissingFileId)]
    [InlineData("fileID: 9, guid: 0000000000000000f000000000000000, type: 0", ReferenceStatus.BuiltIn)]
    [InlineData("fileID: 1, guid: 00000000000000000000000000000000", ReferenceStatus.Resolved)]
    [InlineData("fileID: xyz", ReferenceStatus.Invalid)]
    [InlineData("fileID: 1, guid: xyz", ReferenceStatus.Invalid)]
    [InlineData("fileID: 2, fileID: 1", ReferenceStatus.Invalid)]
    public void ReportsReferenceState(string fields, ReferenceStatus expected)
    {
        var source = UnityYamlFile.Parse("--- !u!1 &1\nGameObject: {" + fields + "}");
        var index = new ReferenceIndex([new UnityAsset("a", source, Meta(GuidA))]);
        Assert.Equal(expected, Assert.Single(index.References).Status);
    }

    [Fact]
    public void DoesNotPickAWinnerForDuplicateGuids()
    {
        var meta = UnityYamlFile.Parse($"guid: {GuidA}\nImporter:\n  ref: {{fileID: 8, guid: {GuidB}}}");
        var index = new ReferenceIndex([new UnityAsset("a", null, meta),
            new UnityAsset("b", null, Meta(GuidB)), new UnityAsset("c", null, Meta(GuidB))]);
        Assert.Contains("Duplicate GUID", Assert.Single(index.Diagnostics));
        var reference = Assert.Single(index.References);
        Assert.True(reference.FromMetadata);
        Assert.Equal(ReferenceStatus.AmbiguousGuid, reference.Status);
        Assert.Null(reference.Target);
    }

    [Fact]
    public void ProjectScanUsesMetadataForOpaqueFilesAndReportsBrokenFiles()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var assets = root.CreateSubdirectory("Assets");
            void Write(string name, string value) => File.WriteAllText(Path.Combine(assets.FullName, name), value);
            Write("binary.asset", "\0\0binary");
            Write("broken.prefab", "bad: [");
            Write("broken.prefab.meta", "guid: invalid");
            Write("gone.asset.meta", "guid: " + GuidB);
            Write("material.mat", $"--- !u!21 &1\nMaterial:\n  m_Ref: {{fileID: 43, guid: {GuidA}, type: 3}}");
            Write("model.fbx", "not: [yaml");
            Write("model.fbx.meta", "guid: " + GuidA);
            var index = UnityProject.Scan(root.FullName);
            var reference = Assert.Single(index.References);
            Assert.Equal(ReferenceStatus.AssetOnly, reference.Status);
            Assert.Equal("Assets/model.fbx", reference.Target.Path);
            Assert.Null(reference.TargetDocument);
            Assert.Contains(index.Diagnostics, d => d.Contains("binary.asset: Binary"));
            Assert.Contains(index.Diagnostics, d => d.Contains("broken.prefab:"));
            Assert.Contains(index.Diagnostics, d => d.Contains("broken.prefab.meta:"));
            Assert.Contains(index.Diagnostics, d => d.Contains("material.mat:"));
            Assert.Contains(index.Diagnostics, d => d.Contains("gone.asset.meta"));
            Assert.DoesNotContain(index.Diagnostics, d => d.Contains("model.fbx"));
        }
        finally { root.Delete(true); }
    }
}
