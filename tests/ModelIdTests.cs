// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum.Prefabs;
using Unilacrum.Importers;
using Xunit;

public class ModelIdTests
{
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
