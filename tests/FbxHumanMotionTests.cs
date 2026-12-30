// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using Unilacrum;
using Unilacrum.Prefabs;
using Xunit;

public class FbxHumanMotionTests
{
    [Theory]
    [InlineData(3, null, true)]
    [InlineData(3, "0", true)]
    [InlineData(3, "1", true)]
    [InlineData(3, "2", false)]
    [InlineData(2, null, false)]
    [InlineData(2, "0", false)]
    [InlineData(2, "1", true)]
    [InlineData(2, "2", false)]
    public void AvatarSetupDefaultsDependOnRigType(int type, string setup, bool local)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "Model.fbx");
            File.WriteAllText(path + ".meta", $"ModelImporter:\n  animationType: {type}\n" +
                (setup == null ? "" : $"  avatarSetup: {setup}\n"));
            Assert.Equal(local, FbxModel.ImportSettings(path).Avatar != null);
        }
        finally { dir.Delete(true); }
    }

    static SceneDocument Model()
    {
        var model = new SceneDocument();
        var bones = new List<SceneHumanBone>();
        var skeleton = new List<SceneSkeletonBone>();
        void Bone(string id, string parent, Vector3 position, string slot = null)
        {
            var node = model.AddNode(id, "src_" + id, parent);
            node.LocalPosition = position;
            skeleton.Add(new(node.Name, position, Quaternion.Identity, Vector3.One, parent == null ? "" : "src_" + parent));
            if (slot != null) bones.Add(new SceneHumanBone(node.Name, slot));
        }
        Bone("root", null, Vector3.Zero);
        Bone("pelvis", "root", Vector3.UnitY, "Hips");
        Bone("spine", "pelvis", new(0, .18f, 0), "Spine");
        Bone("helper", "spine", new(0, .2f, 0));
        Bone("head", "helper", new(0, .25f, 0), "Head");
        foreach (var side in new[] { "Left", "Right" })
        {
            var x = Vector3.UnitX * (side == "Left" ? -1 : 1);
            Bone(side + "arm", "helper", x * .2f, side + "UpperArm");
            Bone(side + "forearm", side + "arm", x * .3f, side + "LowerArm");
            Bone(side + "wrist", side + "forearm", x * .25f, side + "Hand");
            Bone(side + "index", side + "wrist", x * .08f, side + " Index Proximal");
            Bone(side + "mid", side + "index", x * .04f, side + " Index Intermediate");
            Bone(side + "tip", side + "mid", x * .03f, side + " Index Distal");
        }
        foreach (var side in new[] { "Left", "Right" })
        {
            Bone(side + "thigh", "pelvis", new(side == "Left" ? -.1f : .1f, -.04f, 0), side + "UpperLeg");
            Bone(side + "shin", side + "thigh", new(0, -.43f, .03f), side + "LowerLeg");
            Bone(side + "ankle", side + "shin", new(0, -.43f, -.03f), side + "Foot");
        }
        Bone("prop", "root", Vector3.Zero);
        model.Roots.Single().HumanoidAvatar = new SceneHumanoidAvatar("Avatar", bones, skeleton);
        return model;
    }

    static Quaternion Turn(Vector3 axis, float degrees) => Quaternion.CreateFromAxisAngle(axis, degrees * MathF.PI / 180);

    static TransformTrack Rotate(SceneDocument model, string id, Vector3 axis, params float[] degrees)
    {
        var node = model.Nodes.Single(n => n.Id == id);
        return new(id, degrees.Select(a => new SceneTransformSample(node.LocalPosition, Turn(axis, a), node.LocalScale)));
    }

    static SceneAnimation Convert(SceneDocument model, TransformTrack[] tracks, SceneAnimationMask mask = null)
    {
        var source = new SceneAnimation("Motion", 0, 1, 2, tracks, [], "Take", true, [], [], [], mask);
        var converter = new FbxHumanMotion(model, FbxHumanMotion.Avatar(model));
        return source.WithHumanMotion(converter.Convert(source));
    }

    [Fact]
    public void RetainsOriginalTracksAndRetargetablePosesAcrossPackageRoundTrip()
    {
        var model = Model();
        var clip = Convert(model, [Rotate(model, "helper", Vector3.UnitY, 0, 10, 20),
            Rotate(model, "head", Vector3.UnitY, 0, 10, 20),
            Rotate(model, "Leftindex", Vector3.UnitZ, 0, 10, 20)]);
        model.AddAnimation(clip);
        using var stream = new MemoryStream();
        ScenePackage.Write(stream, model);
        stream.Position = 0;
        var saved = ScenePackage.Read(stream).Animations.Single();
        Assert.Equal(3, saved.Transforms.Count);
        var motion = saved.HumanMotion;
        Assert.Equal(95, motion.MuscleNames.Distinct().Count());
        Assert.Equal("Head Turn Left-Right", motion.MuscleNames[14]);
        Assert.Equal("Left Index 1 Stretched", motion.MuscleNames[59]);
        Assert.Equal(.25f, saved.SampleHumanPose(.25).Muscles[14], 5);
        Assert.Equal(1f, saved.SampleHumanPose(1).Muscles[14], 5);
        Assert.NotEqual(motion.Samples[0].Muscles[59], motion.Samples[^1].Muscles[59]);
        Assert.All(motion.Samples, sample =>
        {
            Assert.Equal(4, sample.Goals.Count);
            Assert.Equal(0, sample.Muscles[6]); // No upper chest.
            Assert.All(sample.Goals, g => Assert.Equal(1, g.Rotation.Length(), 5));
        });
    }

    [Fact]
    public void RootMotionKeepsGoalsInBodySpaceAndQuaternionSignsContinuous()
    {
        var model = Model();
        var rig = model.Roots.Single().HumanoidAvatar;
        model.Roots.Single().SetHumanoidAvatarSource("0123456789abcdef0123456789abcdef", 9000000, description: rig);
        model.Roots.Single().HumanoidAvatar = null;
        var track = new TransformTrack("root", new[] { 170f, 180f, -170f }.Select((angle, i) =>
            new SceneTransformSample(new Vector3(i, 0, 0), Turn(Vector3.UnitY, angle), Vector3.One)));
        var poses = Convert(model, [track]).HumanMotion.Samples;
        Assert.True(poses[0].BodyPosition.X + 1 < poses[2].BodyPosition.X);
        Assert.Equal(1, poses[1].BodyPosition.Y, 5);
        for (int i = 1; i < poses.Count; i++)
        {
            Assert.True(Quaternion.Dot(poses[i - 1].BodyRotation, poses[i].BodyRotation) > .99f);
            for (int j = 0; j < 4; j++)
            {
                Assert.True(Vector3.Distance(poses[0].Goals[j].Position, poses[i].Goals[j].Position) < .00001f);
                Assert.True(Quaternion.Dot(poses[0].Goals[j].Rotation, poses[i].Goals[j].Rotation) > .99999f);
            }
        }
    }

    [Fact]
    public void HingeCanCrossExtensionWithoutTwistingTheArmOrLeg()
    {
        var model = Model();
        var clip = Convert(model, [Rotate(model, "Leftforearm", Vector3.UnitY, 10, 0, -40),
            Rotate(model, "Leftshin", Vector3.UnitX, 10, 0, -40)]);
        foreach (int index in new[] { 42, 24 })
        {
            Assert.Equal(1, clip.HumanMotion.Samples[1].Muscles[index], 3);
            Assert.Equal(1.5f, clip.HumanMotion.Samples[2].Muscles[index], 3);
            foreach (var pose in clip.HumanMotion.Samples)
            {
                Assert.Equal(0, pose.Muscles[index - 1], 4);
                Assert.Equal(0, pose.Muscles[index + 1], 4);
            }
        }
    }

    [Fact]
    public void ProjectsAnimatorMusclesAndGoalsWithAdditiveReferenceAndNoSourcePaths()
    {
        var model = Model();
        var source = Convert(model, [Rotate(model, "head", Vector3.UnitY, 0, 20, 40)]);
        var clip = source.WithAdditiveReference(.5);
        var snapshot = AvatarPlayback.ProjectModelClip("clip", "Assets/Test.fbx", model, clip);
        Assert.True(snapshot["humanMotion"].GetValue<bool>());
        Assert.False(snapshot["generic"].GetValue<bool>());
        var curves = snapshot["curves"].Children.ToDictionary(t => t["property"].GetValue<string>());
        Assert.Equal(130, curves.Count);
        Assert.All(curves.Values, t =>
        {
            Assert.Equal("", t["path"].Value);
            Assert.Equal(95L, t["target"]["class"].Value);
            Assert.Equal(8L, t["target"]["custom"].Value);
        });
        Assert.Equal(Enumerable.Range(7, 130).Select(i => (long)i),
            curves.Values.Select(c => c["target"]["attribute"].GetValue<long>()).Order());
        Assert.Equal(59L, curves["LeftHand.Index.1 Stretched"]["muscle"]["index"].Value);
        var head = curves["Head Turn Left-Right"];
        Assert.Equal(.25f, head["reference"].GetValue<float>(), 5);
        Assert.Equal(-1, head["muscle"]["delta"].GetValue<float>(), 5);
        Assert.Equal(7, snapshot["motionSettings"]["m_LeftFootStartX"].Children.Count);
    }

    [Fact]
    public void LimbFingerAndGoalMasksAreIndependentOfExplicitTransformPaths()
    {
        var model = Model();
        var mask = new SceneAnimationMask(AnimationMaskMode.CreateFromThisModel,
            Enumerable.Range(0, 13).Select(i => i is not (0 or 5 or 9 or 12)),
            [("src_pelvis", 1), ("src_prop", 1)]);
        var clip = Convert(model, [Rotate(model, "Leftforearm", Vector3.UnitY, 0, 15, 30),
            Rotate(model, "prop", Vector3.UnitX, 0, 10, 0)], mask);
        var pose = clip.HumanMotion.Samples[^1];
        Assert.Equal(Vector3.Zero, pose.BodyPosition);
        Assert.Equal(0f, pose.Muscles[42]);
        Assert.Equal(Vector3.Zero, pose.GetGoal(HumanGoal.RightHand).Position);
        var snapshot = AvatarPlayback.ProjectModelClip("clip", "Assets/Test.fbx", model, clip);
        var curves = snapshot["curves"].Children.ToDictionary(t => t["property"].GetValue<string>());
        Assert.DoesNotContain("RootT.y", curves.Keys);
        Assert.DoesNotContain("Left Forearm Stretch", curves.Keys);
        Assert.DoesNotContain("RightHandT.y", curves.Keys);
        Assert.Contains("LeftHandT.y", curves.Keys);
        Assert.Contains("LeftHand.Index.1 Stretched", curves.Keys);
        Assert.Equal("src_prop", curves["m_LocalRotation.w"]["path"].Value);
        Assert.DoesNotContain("m_LocalPosition.x", curves.Keys);
    }
}
