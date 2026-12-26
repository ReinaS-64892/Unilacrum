using System.Numerics;
using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;

public class AvatarMaterialTests
{
    const string MaterialType = "PPtr<Material>";
    static readonly AvatarProfile Profile = new(new("Example.dll", "Example", "Descriptor"),
        new("Example.dll", "Example", "Manager"), Vector3.Zero);

    [Fact]
    public void HonorsCapturedVertexStreamsAndChecksTheirShape()
    {
        long Write(byte[] streams)
        {
            var scene = new SceneDocument();
            var root = scene.CreateGameObject("Sample");
            root.MeshId = scene.AddMesh("triangle", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2],
                [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ]).Id;
            root.MaterialId = scene.AddMaterial("white", Vector3.One).Id;
            if (streams != null)
                root.AddSnapshot(new ObjectSnapshot("AvatarMesh.triangle", "Mesh",
                    [SnapshotField.Scalar("streams", "byte[]", streams)]));
            using var output = new MemoryStream();
            PrefabBundleWriter.Write(output, scene, "avatar", BundleTarget.StandaloneWindows64,
                BundleCompression.None, Profile);
            return output.Length;
        }
        var indices = new byte[14];
        long legacy = Write(null);
        Assert.Equal(legacy, Write(indices));
        indices[1] = 1;
        Assert.True(Write(indices) > legacy); // 36 bytes of positions need padding before the normals.
        indices[1] = 4;
        Assert.Throws<InvalidDataException>(() => Write(indices));
        Assert.Throws<InvalidDataException>(() => Write(new byte[13]));
    }

    [Fact]
    public void RendererSettingsAreScopedToAvatarExports()
    {
        var scene = Sample(SnapshotField.Reference("data", MaterialType, "base"));
        scene.Roots.Single().AddSnapshot(new ObjectSnapshot("Renderer.settings", "MeshRenderer", []));
        using var output = new MemoryStream();
        Assert.Throws<InvalidDataException>(() => PrefabBundleWriter.Write(output, scene, "avatar",
            BundleTarget.StandaloneWindows64, BundleCompression.None, Profile));
        Assert.Equal(0, output.Length);
        PrefabBundleWriter.Write(output, scene, "plain", BundleTarget.StandaloneWindows64);
        Assert.True(output.Length > 0);
    }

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
