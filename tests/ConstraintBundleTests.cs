// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;
using F = Unilacrum.SnapshotField;

public class ConstraintBundleTests
{
    static ObjectSnapshot Anchor(string id, string parent) =>
        new("AvatarConstraintSource." + id, "Transform", [
            F.Reference("m_Father", "PPtr<Transform>", parent.Length == 0 ? "" : "AvatarConstraintSource." + parent),
            F.Scalar("m_Name", "string", id), F.Scalar("m_Layer", "int", 0), F.Scalar("m_IsActive", "bool", true),
            F.Group("m_LocalRotation", "Quaternion", "xyzw".Select(c => F.Scalar(c.ToString(), "float", c == 'w' ? 1f : 0f))),
            F.Group("m_LocalPosition", "Vector3", "xyz".Select(c => F.Scalar(c.ToString(), "float", 0f))),
            F.Group("m_LocalScale", "Vector3", "xyz".Select(c => F.Scalar(c.ToString(), "float", 1f)))]);

    [Fact]
    public void SharedExternalTransformsAreNotAvatarChildren()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Avatar");
        root.AddSnapshot(Anchor("child", "frame"));
        root.AddSnapshot(Anchor("frame", ""));
        var plan = new PrefabPlan(scene, BundleTarget.StandaloneWindows64, true);
        Assert.Single(plan.Nodes);
        var anchors = plan.Components.Anchors;
        Assert.Equal(2, anchors.Count);
        var source = F.Reference("sourceTransform", "PPtr<Transform>", "AvatarConstraintSource.child");
        var sdk = F.Reference("SourceTransform", "PPtr<$Transform>", "AvatarConstraintSource.child");
        Assert.Equal(anchors["AvatarConstraintSource.child"].Transform, plan.Components.Resolve(plan, sdk));
        Assert.Equal(anchors["AvatarConstraintSource.child"].Transform, plan.Components.Resolve(plan, source));
        using var w = new BinaryWriter(Stream.Null);
        foreach (var anchor in anchors.Values)
        {
            anchor.WriteObject(w);
            anchor.WriteTransform(w);
        }
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("child")]
    [InlineData("frame")]
    public void RejectsMissingAndCyclicExternalParents(string parent)
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Avatar");
        root.AddSnapshot(Anchor("child", "frame"));
        root.AddSnapshot(Anchor("frame", parent));
        Assert.Throws<InvalidDataException>(() => new PrefabPlan(scene, BundleTarget.StandaloneWindows64, true));
    }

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
