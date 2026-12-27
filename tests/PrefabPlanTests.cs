// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;

public class PrefabPlanTests
{
    [Fact]
    public void SeparatesDeformedInstancesOfSharedGeometryAndPreservesMaterialSharing()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Rig");
        scene.AddMesh("shared", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]);
        scene.AddMaterial("color", Vector3.One);
        var skin = root.CreateChild("Skin");
        var morph = root.CreateChild("Morph");
        foreach (var node in new[] { root, skin, morph })
        {
            node.MeshId = "shared";
            node.MaterialId = "color";
        }
        skin.SetDeformation([new SceneBone(root.Id, Matrix4x4.Identity)],
            [new SceneInfluence(0, 0, 1), new SceneInfluence(1, 0, 1), new SceneInfluence(2, 0, 1)], [], root.Id);
        morph.SetDeformation([], [], [
            new SceneBlendFrame("Up", 50, [Vector3.Zero, Vector3.UnitY, Vector3.Zero]),
            new SceneBlendFrame("Bent", 100, [Vector3.UnitZ, Vector3.Zero, Vector3.Zero]),
            new SceneBlendFrame("Up", 100, [Vector3.Zero, Vector3.UnitY * 2, Vector3.Zero])]);
        var plan = new PrefabPlan(scene, BundleTarget.StandaloneLinux64);
        Assert.Equal(3, plan.Nodes.Values.Select(n => n.Mesh).Distinct().Count());
        Assert.Single(plan.Nodes.Values.Select(n => n.Material).Distinct());
        Assert.Equal(0, plan.Nodes[root.Id].SkinnedMeshRenderer);
        foreach (var node in new[] { skin, morph })
        {
            var item = plan.Nodes[node.Id];
            Assert.NotEqual(0, item.SkinnedMeshRenderer);
            Assert.Equal(0, item.MeshRenderer);
            Assert.Equal(0, item.MeshFilter);
        }
        using var output = new MemoryStream();
        PrefabBundleWriter.Write(output, scene, "rig", plan.Target);
        Assert.True(output.Length > 0);
    }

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
