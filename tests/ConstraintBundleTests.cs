using System.Numerics;
using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;

public class ConstraintBundleTests
{
    [Theory]
    [InlineData(BundleTarget.StandaloneLinux64)]
    [InlineData(BundleTarget.StandaloneWindows64)]
    public void PlansConstraintsWithoutAnSdkOrAnEditorSnapshot(BundleTarget target)
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Rig");
        var driven = root.CreateChild("Driven");
        var first = root.CreateChild("Target");
        var second = root.CreateChild("Up");
        driven.SetConstraints([
            new SceneConstraint(ConstraintKind.Parent, ConstraintAxes.X, true, .5f,
                Vector3.One, Vector3.Zero, [(first.Id, .125f), (second.Id, .875f)],
                new ParentSettings(ConstraintAxes.Y, Vector3.UnitX,
                    [(Vector3.Zero, Vector3.UnitX), (Vector3.UnitY, Vector3.UnitZ)]))]);
        driven.LookAt = new SceneLookAt(first.Id, second.Id, 35);
        var plan = new PrefabPlan(scene, target);
        var components = plan.Components.ByOwner[plan.Nodes[driven.Id].GameObject].ToArray();
        Assert.Empty(plan.Components.Scripts);
        Assert.Equal(2, components.Length);
        var parent = components[0].Snapshot;
        Assert.Equal("ParentConstraint", parent.TypeName);
        Assert.Equal(1f, parent["m_RotationOffsets"].Children[1]["z"].GetValue<float>());
        Assert.Equal(plan.Nodes[second.Id].Transform, plan.Components.Resolve(plan,
            parent["m_Sources"].Children[1]["sourceTransform"]));
        Assert.Equal(plan.Nodes[second.Id].Transform,
            plan.Components.Resolve(plan, components[1].Snapshot["m_WorldUpObject"]));
        using var output = new MemoryStream();
        PrefabBundleWriter.Write(output, scene, "rig", target, BundleCompression.Lz4);
        Assert.True(output.Length > 0);
        Assert.Empty(driven.Snapshots);
    }
}
