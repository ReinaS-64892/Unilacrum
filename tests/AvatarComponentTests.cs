// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;
using F = Unilacrum.SnapshotField;

public class AvatarComponentTests
{
    static readonly AvatarProfile Profile = new(new("Example.dll", "Example", "Descriptor"),
        new("Example.dll", "Example", "Pipeline"), Vector3.Zero);

    [Fact]
    public void CapturedComponentOrderMustBeAPermutationStartingWithTransform()
    {
        (string, long)[] paths = [("Transform", 2), ("Animator", 3), ("PipelineManager", 4), ("AvatarComponent.0", 5)];
        long[] Order(params string[] keys) => ComponentPlan.Order(
            new ObjectSnapshot("GameObject.components", "GameObject", [
                F.Group("m_Component", "vector", keys.Select(k => F.Reference("data", "PPtr<Component>", k)),
                    "PPtr<Component>")
            ]), paths);
        Assert.Equal([2L, 4L, 5L, 3L], Order("Transform", "PipelineManager", "AvatarComponent.0", "Animator"));
        Assert.Throws<InvalidDataException>(() => Order("Animator", "Transform", "PipelineManager", "AvatarComponent.0"));
        Assert.Throws<InvalidDataException>(() => Order("Transform", "PipelineManager", "Animator", "Animator"));
        Assert.Throws<InvalidDataException>(() => Order("Transform", "PipelineManager", "Animator", "AvatarComponent.1"));
        Assert.Throws<InvalidDataException>(() => Order("Transform", "PipelineManager", "Animator"));
    }

    static ObjectSnapshot Chop(int index, string target, string assembly = "VRCSDK3A.dll") =>
        new("AvatarComponent." + index, "VRCHeadChop", [
            F.Scalar("m_Enabled", "bool", true),
            F.Group("targetBones", "HeadChopBone", [
                F.Group("data", "HeadChopBone", [
                    F.Reference("transform", "PPtr<$Transform>", target),
                    F.Scalar("scaleFactor", "float", .25f),
                    F.Scalar("applyCondition", "Enum", 0)])
            ], "HeadChopBone"),
            F.Scalar("globalScaleFactor", "float", .5f)
        ], "VRC.SDK3.Avatars.Components", assembly);

    static void Write(Stream output, SceneDocument scene) => PrefabBundleWriter.Write(output, scene, "avatar",
        BundleTarget.StandaloneWindows64, BundleCompression.Lz4HC, Profile);

    [Fact]
    public void PlansMultipleBehavioursOfOneTypeIndependentlyFromTheirSharedScript()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Sample");
        var child = root.CreateChild("Child");
        root.AddSnapshot(Chop(0, child.Id));
        child.AddSnapshot(Chop(1, root.Id));
        var plan = new PrefabPlan(scene, BundleTarget.StandaloneWindows64, true);
        Assert.Single(plan.Components.Scripts);
        var a = plan.Components.ByOwner[plan.Nodes[root.Id].GameObject].Single();
        var b = plan.Components.ByOwner[plan.Nodes[child.Id].GameObject].Single();
        Assert.NotEqual(a.Path, b.Path);
        Assert.Same(a.Layout, b.Layout);
        using var output = new MemoryStream();
        Write(output, scene);
        Assert.True(output.Length > 0);
    }

    [Fact]
    public void ForbidsUnknownScriptsAndAmbiguousOrMissingLinks()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Sample");
        var child = root.CreateChild("Child");
        root.AddSnapshot(Chop(0, "absent"));
        using var output = new MemoryStream();
        Assert.Throws<NotSupportedException>(() => new PrefabPlan(scene, BundleTarget.StandaloneWindows64));
        Assert.Contains("Unresolved", Assert.Throws<InvalidDataException>(() => Write(output, scene)).Message);
        child.AddSnapshot(Chop(0, root.Id));
        Assert.Contains("Ambiguous", Assert.Throws<InvalidDataException>(() => Write(output, scene)).Message);
        var other = new SceneDocument();
        other.CreateGameObject("Sample").AddSnapshot(Chop(0, "", "Other.dll"));
        Assert.Contains("identity", Assert.Throws<InvalidDataException>(() => Write(output, other)).Message);
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void ChecksTheTargetTypeEvenWhenBothBehavioursHaveTheSameOwner()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Sample");
        void Add(int index, string type) => root.AddSnapshot(new ObjectSnapshot("AvatarComponent." + index,
            type, [], "VRC.SDK3.Dynamics.PhysBone.Components", "VRC.SDK3.Dynamics.PhysBone.dll"));
        Add(0, "VRCPhysBone");
        Add(1, "VRCPhysBoneCollider");
        Add(2, "VRCPhysBoneCollider");
        var plan = new PrefabPlan(scene, BundleTarget.StandaloneWindows64, true);
        var components = plan.Components;
        long Resolve(string key) => components.Resolve(plan, F.Reference("data", "PPtr<$VRCPhysBoneColliderBase>", key));
        Assert.Equal(0, Resolve(""));
        Assert.NotEqual(Resolve("AvatarComponent.1"), Resolve("AvatarComponent.2"));
        Assert.Throws<InvalidDataException>(() => Resolve("AvatarComponent.0"));
        Assert.Throws<InvalidDataException>(() => Resolve(root.Id));
    }

    [Theory]
    [InlineData(false, 4L, "gameObject")]
    [InlineData(true, 2147483648L, "ID")]
    public void RequiresLocalOwnersAndRepresentableNetworkIds(bool local, long id, string invalid)
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Sample");
        root.AddSnapshot(new ObjectSnapshot("AvatarDescriptor", "Descriptor", [
            F.Group("networkIDs", "NetworkIDPair", [
                F.Group("data", "NetworkIDPair", [
                    F.Reference("gameObject", "PPtr<$GameObject>", local ? root.Id : "other"),
                    F.Scalar("ID", "int", id),
                    F.Group("SerializedTypeNames", "vector", [], "string")])
            ], "NetworkIDPair")]));
        using var output = new MemoryStream();
        Assert.Contains(invalid, Assert.Throws<InvalidDataException>(() => Write(output, scene)).Message);
        Assert.Equal(0, output.Length);
    }
}
