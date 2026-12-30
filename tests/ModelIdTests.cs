// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum.Prefabs;
using Unilacrum.Importers;
using Unilacrum;
using Unilacrum.Yaml;
using System.Text;
using Xunit;

public class ModelIdTests
{
    static FbxObjectIds Read(string metadata)
    {
        using var data = new MemoryStream(Encoding.UTF8.GetBytes(metadata));
        return new FbxObjectIds(UnityYamlFile.Read(data));
    }

    [Fact]
    public void LegacyModelTableCanIncludeEditorImportLogs()
    {
        const string metadata = """
            ModelImporter:
              fileIDToRecycleName:
                100000: //RootNode
                2186277476908879412: ImportLogs
                4300002: Body
            """;
        var ids = Read(metadata);
        Assert.Equal(100000, ids.GameObject(""));
        Assert.Equal(4300002, ids.Mesh("Body"));
        Assert.Throws<InvalidDataException>(() => Read(metadata.Replace("ImportLogs", "Body")));
        Assert.Throws<InvalidDataException>(() => Read(metadata.Replace("2186277476908879412", "1")));
    }

    [Fact]
    public void SavedModelIdentitiesOverrideGeneratedKeysPerTypeAndName()
    {
        var ids = Read("""
            ModelImporter:
              internalIDToNameTable:
              - first: {1: -12}
                second: //RootNode
              - first: {43: -42}
                second: Body
              - first: {21: 59}
                second: Body
              - first: {74: 60}
                second: Jump
              fileIDToRecycleName:
                400002: Arm
                4300002: Body
              animations:
                clipAnimations:
                - {name: Jump, internalID: 61}
                - {name: Step, internalID: -62}
            """);
        Assert.Equal(-12, ids.GameObject(""));
        Assert.Equal(ModelIds.GameObject("/Arm"), ids.GameObject("/Arm"));
        Assert.Equal(400002, ids.Component("/Rig/Arm", 4, "Transform"));
        Assert.Equal(ModelIds.Component("/Rig/Arm", "MeshRenderer"), ids.Component("/Rig/Arm", 23, "MeshRenderer"));
        Assert.Equal(-42, ids.Mesh("Body"));
        Assert.Equal(ModelIds.Mesh("Other"), ids.Mesh("Other"));
        Assert.True(ids.HasMaterialIds);
        Assert.True(ids.TryGetMaterial("Body", out long id));
        Assert.Equal(59, id);
        SceneAnimation[] clips = [new("Jump", 0, 0, 1, []), new("Step", 0, 0, 1, []),
            new("Run", 0, 0, 1, []), new("Run", 0, 0, 1, [])];
        Assert.Same(clips[0], ids.FindClip(clips, 60));
        Assert.Null(ids.FindClip(clips, 61));
        Assert.Same(clips[1], ids.FindClip(clips, -62));
        Assert.Same(clips[3], ids.FindClip(clips, ModelIds.AnimationClip("Run", 1)));
        Assert.Null(ids.FindClip(clips, 7400000));
        var generated = Read("guid: abcdef0123456789abcdef0123456789");
        Assert.Same(clips[1], generated.FindClip([clips[1]], 7400000));
        Assert.Throws<InvalidDataException>(() => generated.FindClip(clips, 7400000));
    }

    [Fact]
    public void ImportedClipIdsRequireTheSavedOrGeneratedIdentity()
    {
        // AssetDatabase.TryGetGUIDAndLocalFileIdentifier on a one-clip synthetic
        // FBX, with and without an entry in the importer table (6000.0.67f1).
        var clip = new SceneAnimation("Bounce", 0, 0, 1, []);
        var generated = Read("ModelImporter: {internalIDToNameTable: []}");
        const long generatedId = -2597794908530434257;
        Assert.Equal(generatedId, ModelIds.AnimationClip("Bounce"));
        Assert.Same(clip, generated.FindClip([clip], generatedId));
        Assert.Null(generated.FindClip([clip], 7400000));
        var registered = Read("""
            ModelImporter:
              internalIDToNameTable:
              - {first: {74: 7400000}, second: Bounce}
            """);
        Assert.Same(clip, registered.FindClip([clip], 7400000));
        Assert.Null(registered.FindClip([clip], generatedId));
        var duplicate = Read("""
            ModelImporter:
              internalIDToNameTable:
              - {first: {74: 7400000}, second: Bounce}
              - {first: {74: 7400000}, second: Other}
            """);
        Assert.Throws<InvalidDataException>(() => duplicate.FindClip([clip], 7400000));
    }

    [Fact]
    public void RejectsConflictingAndNullModelIdentities()
    {
        Assert.Throws<InvalidDataException>(() => Read("""
            ModelImporter:
              internalIDToNameTable:
              - {first: {43: 1}, second: Body}
              - {first: {43: 2}, second: Body}
            """));
        Assert.Throws<InvalidDataException>(() => Read("""
            ModelImporter:
              internalIDToNameTable:
              - {first: {43: 0}, second: Body}
            """));
    }

    // Public API observations from the synthetic FBX fixtures, Unity 6000.0.67f1.
    [Fact]
    public void PathTypeAndHierarchyAreSignificant()
    {
        Assert.Equal(919132149155446097L, ModelIds.GameObject(""));
        Assert.Equal(-8679921383154817045L, ModelIds.Component("", "Transform"));
        Assert.Equal(4811650537778776351L, ModelIds.Component("/Arm/Tip", "Transform"));
        Assert.Equal(-5425620101059455321L, ModelIds.GameObject("/左 腕/先端"));
        Assert.Equal(-6743555939319559814L, ModelIds.GameObject("/Arm 1"));
        Assert.Equal(-3387599253219119134L, ModelIds.Component("/Body", "MeshFilter"));
        Assert.Equal(-6652725513331149018L, ModelIds.Component("/Body", "MeshRenderer"));
        Assert.Equal(2959467708922500008L, ModelIds.Mesh("Body"));
        Assert.NotEqual(ModelIds.GameObject("/Tip"), ModelIds.GameObject("/Arm/Tip"));
    }

    [Fact]
    public void ProjectsSignedIdsThroughTwoInstances()
    {
        long first = ModelIds.Instance(ModelIds.Component("", "Transform"), 8908722580206202025);
        Assert.Equal(8946570538697640770, first);
        Assert.Equal(1859138680690622509, ModelIds.Instance(first, 7342105746303912815));
    }

    [Fact]
    public void ScriptedImportsShareTheModelHashAndCountOccurrencesPerSource()
    {
        PrefabImportContext Context() => new("example.layers", "abcdef0123456789abcdef0123456789");
        var context = Context();
        var root = context.AddRoot("//RootNode", "root");
        Assert.Equal(ModelIds.GameObject(""), root.GameObject);
        Assert.Equal(ModelIds.Component("", "Transform"), root.Transform);
        var arm = root.AddChild("Arm");
        var tip = arm.AddChild("Tip");
        Assert.Equal(ModelIds.Component("/Arm/Tip", "Transform"), tip.Transform);
        Assert.Equal(ModelIds.Mesh("Body"), context.AddSubAsset("Body", "Mesh"));
        Assert.Equal(ModelIds.Mesh("Body", 1), context.AddSubAsset("Body", "Mesh"));

        var duplicate = arm.AddChild("Tip");
        Assert.NotEqual(tip.GameObject, duplicate.GameObject);
        Assert.NotEqual(tip.Transform, duplicate.Transform);
        var script = tip.AddBehaviour("Tools.Layer");
        Assert.NotEqual(script, tip.AddBehaviour("Tools.Layer"));
        Assert.NotEqual(script, tip.AddBehaviour("Other.Layer"));
        Assert.NotEqual(script, context.AddScriptableObject("Layer"));
        Assert.Equal(script, Context().AddRoot("//RootNode", "root").AddChild("Arm").AddChild("Tip").AddBehaviour("Tools.Layer"));
        Assert.NotEqual(root.GameObject, Context().AddRoot("Canvas", "root").GameObject);
        Assert.Throws<ArgumentOutOfRangeException>(() => ImportedObjectIds.FileId("Mesh", "Body", -1));
    }
}
