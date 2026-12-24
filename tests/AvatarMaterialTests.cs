using System.Numerics;
using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;

public class AvatarMaterialTests
{
    const string MaterialType = "PPtr<Material>";

    static SceneDocument Sample(params SnapshotField[] slots)
    {
        var scene = new SceneDocument();
        var node = scene.AddNode("root", "Sample");
        node.MeshId = scene.AddMesh("face", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]).Id;
        node.MaterialId = scene.AddMaterial("base", Vector3.One).Id;
        scene.AddMaterial("overlay", Vector3.UnitY);
        node.AddSnapshot(new ObjectSnapshot("Renderer.materials", "MeshRenderer", [
            SnapshotField.Group("m_Materials", "vector", slots, MaterialType)]));
        return scene;
    }

    [Fact]
    public void RetainsExtraPassesAndNullSlotsOnlyInTheAvatarProfile()
    {
        var scene = Sample(SnapshotField.Reference("data", MaterialType, "base"),
            SnapshotField.Reference("data", MaterialType, "overlay"),
            SnapshotField.Reference("data", MaterialType, ""),
            SnapshotField.Reference("data", MaterialType, "base"));
        var plan = new PrefabPlan(scene, BundleTarget.StandaloneWindows64, allowAvatarRoot: true);
        var first = plan.Materials["base"];
        var second = plan.Materials["overlay"];
        Assert.NotEqual(first, second);
        Assert.Equal(new long[] { first, second, 0, first }, plan.Nodes["root"].MaterialSlots);
        var plain = new PrefabPlan(scene, BundleTarget.StandaloneWindows64);
        Assert.Single(plain.Materials);
        Assert.Single(plain.Nodes["root"].MaterialSlots);
    }

    [Fact]
    public void RejectsMissingOrIllTypedRendererReferences()
    {
        foreach (var invalid in new[] {
            SnapshotField.Reference("data", MaterialType, "missing"),
            SnapshotField.Reference("data", "PPtr<Mesh>", "base"),
            SnapshotField.Scalar("data", MaterialType, "base")
        })
            Assert.Throws<InvalidDataException>(() =>
                new PrefabPlan(Sample(invalid), BundleTarget.StandaloneWindows64, allowAvatarRoot: true));
    }
}
