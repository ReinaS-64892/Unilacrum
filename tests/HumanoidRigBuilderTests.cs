// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using Unilacrum;
using Unilacrum.AssetBundle;
using Unilacrum.Prefabs;
using Xunit;

public class HumanoidRigBuilderTests
{
    static SceneDocument Sample(bool accessories = false, bool nested = false)
    {
        var scene = new SceneDocument();
        var bones = new List<SceneHumanBone>();
        var skeleton = new List<SceneSkeletonBone>();
        SceneNode Add(string name, SceneNode parent, Vector3 position, bool mapped = true)
        {
            var node = scene.AddNode(name, name, parent?.Id);
            node.LocalPosition = position;
            skeleton.Add(new SceneSkeletonBone(name, position, Quaternion.Identity, Vector3.One, parent?.Name ?? ""));
            if (mapped) bones.Add(new SceneHumanBone(name, name));
            return node;
        }
        var root = Add("Avatar", nested ? scene.AddNode("Outer", "Outer") : null, Vector3.Zero, false);
        var hips = Add("Hips", root, Vector3.UnitY);
        var spine = Add("Spine", hips, new(0,.2f,0));
        var helper = Add("Helper", spine, new(0,.1f,0), false);
        Add("Head", helper, new(0,.3f,0));
        foreach (var side in new[] { "Left", "Right" })
        {
            var x = side == "Left" ? Vector3.UnitX : -Vector3.UnitX;
            var arm = Add(side+"UpperArm", spine, x*.2f);
            var elbow = Add(side+"LowerArm", arm, x*.3f);
            var hand = Add(side+"Hand", elbow, x*.25f);
            if (accessories)
            {
                var accessory = scene.AddNode(side + "Accessory", "Accessory", hand.Id);
                accessory.LocalPosition = x * .02f;
                skeleton.Add(new SceneSkeletonBone(accessory.Name, x * .03f, Quaternion.Identity, Vector3.One, hand.Name));
            }
        }
        foreach (var side in new[] { "Left", "Right" })
        {
            var leg = Add(side+"UpperLeg", hips, new(side=="Left"?.1f:-.1f,0,0));
            var knee = Add(side+"LowerLeg", leg, new(0,-.45f,0));
            Add(side+"Foot", knee, new(0,-.45f,0));
        }
        root.HumanoidAvatar = new SceneHumanoidAvatar("Sample", bones, skeleton);
        return scene;
    }

    [Fact]
    public void AnimatorRigPathsStartAtTheChild()
    {
        var scene = Sample(nested: true);
        var child = scene.Nodes.Single(n => n.Id == "Avatar");
        scene.AddNode("Other", "Hips", "Outer");
        var rig = HumanoidRigBuilder.BuildForAnimator(child, child.HumanoidAvatar);
        child.AddSnapshot(rig);
        var paths = rig["m_TOS"].Children.Select(p => p["second"].GetValue<string>()).ToArray();
        Assert.Contains("Hips/Spine", paths);
        Assert.DoesNotContain("Avatar/Hips", paths);
        PrefabPlan Plan() => new(scene, BundleTarget.StandaloneWindows64, true);
        Assert.Throws<InvalidDataException>(() => Plan());
        var link = SnapshotField.Reference("m_Avatar", "PPtr<Avatar>", child.Id);
        child.AddSnapshot(new ObjectSnapshot("AvatarComponent.1", "Animator", new[] { link },
            "UnityEngine", "UnityEngine.AnimationModule.dll"));
        var plan = Plan();
        Assert.Equal(plan.Components.ChildRigs[child.Id], plan.Components.Resolve(plan, link));
        Assert.Throws<InvalidDataException>(() => plan.Components.Resolve(plan,
            SnapshotField.Reference("m_Avatar", "PPtr<Avatar>", "Outer")));
    }

    [Fact]
    public void CreatesPlayerRigWithoutCapturedData()
    {
        var scene = Sample();
        scene.Roots.Single().AddSnapshot(HumanoidRigBuilder.Build(scene));
        using var package = new MemoryStream();
        ScenePackage.Write(package, scene);
        package.Position = 0;
        var copy = ScenePackage.Read(package);
        var rig = copy.Roots.Single().Snapshots["Animator.avatar"];
        var constant = rig["m_Avatar"];
        var human = constant["m_Human"]["data"];
        Assert.Equal(5352UL, rig["m_AvatarSize"].GetValue<ulong>());
        Assert.Equal(25, human["m_HumanBoneIndex"].Children.Count);
        Assert.Equal(15, human["m_LeftHand"]["data"]["m_HandBoneIndex"].Children.Count);
        Assert.Equal(15, human["m_Skeleton"]["data"]["m_AxesArray"].Children.Count);
        Assert.Equal(3L, constant["m_HumanSkeletonReverseIndexArray"].Children[3].GetValue<long>());
        Assert.Equal(-1L, human["m_Skeleton"]["data"]["m_Node"].Children[3]["m_AxesId"].GetValue<long>());
        Assert.Equal(.3f, human["m_SkeletonPose"]["data"]["m_X"].Children[4]["t"]["y"].GetValue<float>(), 5);
        Assert.Equal("Hips/Spine/Helper/Head", rig["m_TOS"].Children[4]["second"].GetValue<string>());
        using var output = new MemoryStream();
        PrefabBundleWriter.Write(output, copy, "avatar", BundleTarget.StandaloneWindows64, BundleCompression.None,
            new AvatarProfile(new("A.dll", "Example", "Descriptor"), new("A.dll", "Example", "Pipeline"), Vector3.Zero));
        Assert.True(output.Length > 0);
    }

    static Quaternion Rotation(SnapshotField q) => new(q["x"].GetValue<float>(), q["y"].GetValue<float>(),
        q["z"].GetValue<float>(), q["w"].GetValue<float>());

    [Theory]
    [InlineData(90, true, true)]
    [InlineData(-90, true, false)]
    [InlineData(90, false, true)]
    [InlineData(30, false, false)]
    [InlineData(0, false, true)]
    public void AutoMappingCompensatesParentTiltOnlyOnce(int degrees, bool counterRotated, bool toes)
    {
        var scene = Sample();
        var root = scene.Roots.Single();
        root.HumanoidAvatar = null;
        var anchor = scene.AddNode("anchor", "Anchor", root.Id);
        anchor.LocalRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, degrees * MathF.PI / 180);
        var hips = scene.Nodes.Single(n => n.Name == "Hips");
        hips.SetParent(anchor);
        if (counterRotated)
        {
            hips.LocalRotation = Quaternion.Inverse(anchor.LocalRotation);
            hips.LocalPosition = Vector3.Transform(Vector3.UnitY, hips.LocalRotation);
        }
        if (toes)
            foreach (string side in new[] { "Left", "Right" })
                scene.AddNode(side + "Toes", side + "Toes", side + "Foot").LocalPosition = new(0, -.05f, .12f);

        var original = hips.LocalRotation;
        var rig = FbxHumanoid.ReadAvatar(null, scene, "Auto", false);
        Assert.NotNull(rig);
        var bone = rig.Skeleton.Single(b => b.Name == "Hips");
        var up = Vector3.Transform(Vector3.UnitY, anchor.LocalRotation * bone.Rotation);
        Assert.True(Vector3.Distance(up, Vector3.UnitY) < 1e-5f);
        Assert.Equal(toes ? .95f * 1.03f : 1f, Vector3.Transform(bone.Position, anchor.LocalRotation).Y, 5);
        Assert.Equal(original, hips.LocalRotation);
        var human = HumanoidRigBuilder.Build(scene, rig)["m_Avatar"]["m_Human"]["data"];
        var rotation = Rotation(human["m_SkeletonPose"]["data"]["m_X"].Children[1]["q"]);
        Assert.True(Vector3.Distance(Vector3.Transform(Vector3.UnitY, rotation), Vector3.UnitY) < 1e-5f);
    }

    [Fact]
    public void ForearmsHaveMirroredNeutralSwingAndDifferentBendAndTwistLimits()
    {
        var rig = HumanoidRigBuilder.Build(Sample());
        var human = rig["m_Avatar"]["m_Human"]["data"];
        var skeleton = human["m_Skeleton"]["data"];
        foreach (var (slot, side) in new[] { (16, 1), (17, -1) })
        {
            int node = (int)human["m_HumanBoneIndex"].Children[slot].GetValue<long>();
            int axis = (int)skeleton["m_Node"].Children[node]["m_AxesId"].GetValue<long>();
            var joint = skeleton["m_AxesArray"].Children[axis];
            var neutral = Rotation(joint["m_PreQ"]) * Quaternion.Inverse(Rotation(joint["m_PostQ"]));
            Assert.Equal(side * .839f, neutral.Y / neutral.W, 5);
            Assert.Equal((float)-side, joint["m_Sgn"]["z"].GetValue<float>());
            Assert.Equal(MathF.PI / 2, joint["m_Limit"]["m_Max"]["x"].GetValue<float>(), 5);
            Assert.Equal(0, joint["m_Limit"]["m_Max"]["y"].GetValue<float>());
            Assert.Equal(-80 * MathF.PI / 180, joint["m_Limit"]["m_Min"]["z"].GetValue<float>(), 5);
            Assert.Equal(.25f, joint["m_Length"].GetValue<float>(), 5);
        }
        Assert.Equal(1, human["m_HumanBoneMass"].Children.Sum(f => f.GetValue<float>()), 5);
        Assert.Equal(human["m_RootX"]["t"]["y"].GetValue<float>(), human["m_Scale"].GetValue<float>());
    }

    [Fact]
    public void AccessoryCaseFallbackRequiresOneUnmappedLeafUnderItsDeclaredParent()
    {
        var scene = Sample();
        var root = scene.Roots.Single();
        var rig = root.HumanoidAvatar;
        var parent = scene.Nodes.Single(n => n.Name == "RightFoot");
        var child = scene.AddNode("leaf", "Badge", parent.Id);
        SceneHumanoidAvatar WithLeaf(string parentName) => new("Variant", rig.Human,
            rig.Skeleton.Append(new SceneSkeletonBone("badge", Vector3.Zero, Quaternion.Identity, Vector3.One, parentName)));
        var description = WithLeaf("RightFoot");
        Assert.EndsWith("/RightFoot/Badge", description.WithModelPose(scene).ResolveSkeleton(scene).Paths.Last());
        Assert.Throws<InvalidDataException>(() => WithLeaf("").ResolveSkeleton(scene));
        Assert.Throws<InvalidDataException>(() => WithLeaf("Hips").ResolveSkeleton(scene));
        child.Name = "Other";
        Assert.Throws<InvalidDataException>(() => description.ResolveSkeleton(scene));
        child.Name = "Badge";
        var sibling = scene.AddNode("second", "BADGE", parent.Id);
        Assert.Throws<InvalidDataException>(() => description.ResolveSkeleton(scene));
        sibling.Name = "badge";
        Assert.Equal("second", description.ResolveSkeleton(scene).Nodes.Last().Id);
        sibling.Name = "Other";
        scene.AddNode("tip", "Tip", child.Id);
        Assert.Throws<InvalidDataException>(() => description.ResolveSkeleton(scene));

        var human = Sample();
        human.Nodes.Single(n => n.Name == "Head").Name = "head";
        Assert.Throws<InvalidDataException>(() => HumanoidRigBuilder.Build(human));
    }

    [Fact]
    public void PreservesThreeDistinctPosesAcrossPackageRoundTrip()
    {
        var prefab = Sample();
        var root = prefab.Roots.Single();
        var model = Sample();
        var original = Quaternion.CreateFromAxisAngle(Vector3.UnitX, .35f);
        var edited = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .5f);
        model.Nodes.Single(n => n.Name == "Head").LocalRotation = original;
        prefab.Nodes.Single(n => n.Name == "Head").LocalRotation = edited;
        root.Name = "Renamed";
        root.HumanoidAvatar = root.HumanoidAvatar.CreateAvatar("Rebuilt", false, true, 1.25f, true).WithModelPose(model);
        using var file = new MemoryStream();
        ScenePackage.Write(file, prefab);
        file.Position = 0;
        var copy = ScenePackage.Read(file);
        var rig = HumanoidRigBuilder.Build(copy);
        var avatar = rig["m_Avatar"];
        Assert.Equal(edited, copy.Nodes.Single(n => n.Name == "Head").LocalRotation);
        Assert.Equal(original, Rotation(avatar["m_DefaultPose"]["data"]["m_X"].Children[4]["q"]));
        Assert.Equal(Quaternion.Identity, Rotation(avatar["m_AvatarSkeletonPose"]["data"]["m_X"].Children[4]["q"]));
        Assert.True(rig["m_HumanDescription"]["m_HasExtraRoot"].GetValue<bool>());
        Assert.Equal(1.25f, rig["m_HumanDescription"]["m_GlobalScale"].GetValue<float>());
    }

    [Fact]
    public void EditedDescriptionCanUseTheOriginalModelHierarchy()
    {
        var source = Sample(accessories: true);
        var optimized = Sample();
        var original = source.Roots.Single().HumanoidAvatar;
        var edited = original.CreateAvatar("Rebuilt", false, true, 1.25f, true).WithModelPose(source);
        Assert.Throws<InvalidDataException>(() => HumanoidRigBuilder.Build(optimized, edited));
        var rig = HumanoidRigBuilder.Build(source, edited);
        Assert.Equal(1.25f, rig["m_HumanDescription"]["m_GlobalScale"].GetValue<float>());
        Assert.Equal(original.Skeleton.Count, rig["m_HumanDescription"]["m_Skeleton"].Children.Count);
        Assert.NotEqual("Rebuilt", source.Roots.Single().HumanoidAvatar.Name);
    }

    [Fact]
    public void DuplicateAccessoryNamesKeepPathSpecificDefaultsAndResolvePoseByName()
    {
        var rig = HumanoidRigBuilder.Build(Sample(accessories: true));
        var avatar = rig["m_Avatar"];
        float[] Positions(string key) => avatar[key]["data"]["m_X"].Children
            .Where((_, i) => rig["m_TOS"].Children[i]["second"].GetValue<string>().EndsWith("/Accessory"))
            .Select(x => x["t"]["x"].GetValue<float>()).ToArray();
        Assert.Equal(new[] { .02f, -.02f }, Positions("m_DefaultPose"));
        Assert.Equal(new[] { -.03f, -.02f }, Positions("m_AvatarSkeletonPose"));
    }

    [Fact]
    public void RejectsAmbiguousSiblingAndCollapsedTorso()
    {
        var scene = Sample();
        scene.AddNode("another", "Head", "Helper");
        Assert.Throws<InvalidDataException>(() => HumanoidRigBuilder.Build(scene));
        scene = Sample();
        var root = scene.Roots.Single();
        var rig = root.HumanoidAvatar;
        root.HumanoidAvatar = new SceneHumanoidAvatar("Collapsed", rig.Human, rig.Skeleton.Select(b =>
            new SceneSkeletonBone(b.Name, Vector3.Zero, b.Rotation, b.Scale, b.ParentName)));
        Assert.Throws<InvalidDataException>(() => HumanoidRigBuilder.Build(scene));
    }

    [Fact]
    public void RejectsSwappedHands()
    {
        var scene = Sample();
        var root = scene.Roots.Single();
        var rig = root.HumanoidAvatar;
        root.HumanoidAvatar = new SceneHumanoidAvatar("Invalid", rig.Human.Select(b =>
            new SceneHumanBone(b.BoneName, b.HumanName switch {
                "LeftHand" => "RightHand", "RightHand" => "LeftHand", _ => b.HumanName
            })), rig.Skeleton);
        Assert.Throws<InvalidDataException>(() => HumanoidRigBuilder.Build(scene));
    }

    [Fact]
    public void PreviewDropsOnlyMissingAccessorySubtreesAndTheirDefaultPoses()
    {
        var scene = Sample();
        var root = scene.Roots.Single();
        var rig = root.HumanoidAvatar;
        var branch = scene.AddNode("Old", "Old", "Spine");
        scene.AddNode("Tip", "Tip", branch.Id);
        var bones = rig.Skeleton.ToList();
        bones.Insert(3, new SceneSkeletonBone("Old", Vector3.Zero, Quaternion.Identity, Vector3.One, "Spine"));
        bones.Insert(4, new SceneSkeletonBone("Tip", Vector3.Zero, Quaternion.Identity, Vector3.One, "Old"));
        var stale = new SceneHumanoidAvatar("Stale", rig.Human, bones).WithModelPose(scene);
        branch.Name = "Different";
        Assert.Throws<InvalidDataException>(() => stale.ResolveSkeleton(scene));
        var repaired = stale.WithoutMissingBranches(scene);
        Assert.Equal(rig.Skeleton.Select(b => b.Name), repaired.Skeleton.Select(b => b.Name));
        Assert.Equal(repaired.Skeleton.Count, repaired.DefaultPose.Count);
        Assert.Equal(rig.Skeleton.Count + 2, stale.Skeleton.Count);
        HumanoidRigBuilder.Build(scene, repaired);
        scene.Nodes.Single(n => n.Name == "Helper").Name = "Missing";
        Assert.Same(stale, stale.WithoutMissingBranches(scene));
    }

    [Fact]
    public void MovedAccessoryKeepsDeclaredSiblingsAndRequiresUniqueIdentity()
    {
        var scene = Sample();
        var rig = scene.Roots.Single().HumanoidAvatar;
        var bones = rig.Skeleton.ToList();
        bones.Insert(4, new SceneSkeletonBone("Charm", Vector3.Zero, Quaternion.Identity, Vector3.One, "Helper"));
        bones.Insert(5, new SceneSkeletonBone("Tip", Vector3.Zero, Quaternion.Identity, Vector3.One, "Charm"));
        scene.AddNode("Charm", "Charm", "Hips").CreateChild("Tip");
        var stale = new SceneHumanoidAvatar("Stale", rig.Human, bones);
        var resolved = stale.ResolveSkeleton(scene);
        Assert.Equal("Hips/Charm/Tip", resolved.Paths[5]);
        Assert.Equal("Hips/Spine/Helper/Head", resolved.Paths[6]);
        scene.AddNode("Other", "Charm", "Spine");
        Assert.Throws<InvalidDataException>(() => stale.ResolveSkeleton(scene));
    }

    [Theory]
    [InlineData("Head")]
    [InlineData("Helper")]
    public void MovingMappedBoneOrItsAncestorRemainsInvalid(string name)
    {
        var scene = Sample();
        scene.Nodes.Single(n => n.Name == name).SetParent(scene.Nodes.Single(n => n.Name == "Hips"));
        Assert.Throws<InvalidDataException>(() => scene.Roots.Single().HumanoidAvatar.ResolveSkeleton(scene));
    }

    [Fact]
    public void RejectsMissingTransform()
    {
        var scene = Sample();
        scene.Nodes.Single(n => n.Name == "Head").Name = "Other";
        Assert.Throws<InvalidDataException>(() => HumanoidRigBuilder.Build(scene));
    }
}
