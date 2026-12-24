using System.Numerics;
using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;

public class PrefabPlanTests
{
    [Theory]
    [InlineData(BundleTarget.StandaloneLinux64)]
    [InlineData(BundleTarget.StandaloneWindows64)]
    public void AllocatesDistinctObjectsAndReusesSharedResources(BundleTarget target)
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Root");
        scene.AddMesh("same", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]);
        scene.AddMaterial("same", Vector3.One);
        var a = root.CreateChild("Child");
        var b = root.CreateChild("Child");
        a.MeshId = b.MeshId = a.MaterialId = b.MaterialId = "same";
        a.MeshCollider = true;
        var plan = new PrefabPlan(scene, target);
        Assert.NotEqual(0, plan.Nodes[a.Id].MeshCollider);
        Assert.Equal(0, plan.Nodes[b.Id].MeshCollider);
        Assert.Equal(target, plan.Target);
        Assert.Equal(0, plan.Nodes[root.Id].ParentTransform);
        Assert.Equal(plan.Nodes[root.Id].Transform, plan.Nodes[a.Id].ParentTransform);
        Assert.Equal(plan.Nodes[a.Id].Mesh, plan.Nodes[b.Id].Mesh);
        Assert.Equal(plan.Nodes[a.Id].Material, plan.Nodes[b.Id].Material);
        var ids = plan.Nodes.Values.SelectMany(n => new[] { n.GameObject, n.Transform, n.MeshFilter, n.MeshRenderer, n.MeshCollider })
            .Where(id => id != 0).Concat(plan.Meshes.Values).Concat(plan.Materials.Values).Append(plan.BundleId);
        Assert.Equal(14, ids.Distinct().Count());
    }

    [Fact]
    public void RejectsAmbiguousRootsAndUnsupportedComponents()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Root");
        root.AddBoxCollider(Vector3.One);
        Assert.Throws<NotSupportedException>(() => new PrefabPlan(scene, BundleTarget.StandaloneLinux64));
        scene.CreateGameObject("Other");
        Assert.Throws<InvalidDataException>(() => new PrefabPlan(scene, BundleTarget.StandaloneLinux64));
    }
}
