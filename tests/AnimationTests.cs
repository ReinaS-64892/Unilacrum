// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using System.Numerics;
using Unilacrum;
using Xunit;

public class AnimationTests
{
    [Fact]
    public void SharedHumanoidKeysSurviveBindingAndMotionReplacement()
    {
        var pose = new SceneHumanPose(Vector3.Zero, Quaternion.Identity, [0]);
        AnimatorCurve Jaw(float value) => new("Jaw Close", [new AnimatorKey(0, value, 0, 0)]);
        SceneHumanMotion Motion(AnimatorCurve curve) => new(["Jaw Close"], [pose, pose], [curve]);
        BoundCurve Bind(AnimatorCurve curve) => new("", "UnityEngine.Animator", curve);
        var original = Jaw(.25f);
        var scene = new SceneDocument();
        scene.AddNode("root", "Root");
        scene.AddAnimation(new SceneAnimation("Face", 0, 1, 1, []).WithHumanMotion(Motion(original)));
        scene.SetImportedCurves(0, [Bind(original)]);
        scene = RoundTrip(scene);
        var clip = scene.Animations.Single();
        Assert.Same(clip.HumanMotion.SourceCurves.Single(), clip.ImportedCurves.Single().Curve);

        scene.SetHumanMotion(0, Motion(Jaw(.75f)));
        scene = RoundTrip(scene);
        clip = scene.Animations.Single();
        Assert.Equal(.75f, clip.SampleHumanPose(.5).Muscles.Single());
        Assert.Equal(.25f, clip.ImportedCurves.Single().Curve.Evaluate(.5));
        scene.SetImportedCurves(0, [Bind(Jaw(.5f))]);
        Assert.Equal(.5f, RoundTrip(scene).Animations.Single().ImportedCurves.Single().Curve.Evaluate(.5));

        static SceneDocument RoundTrip(SceneDocument source)
        {
            using var bytes = new MemoryStream();
            ScenePackage.Write(bytes, source);
            bytes.Position = 0;
            using (var zip = new ZipArchive(bytes, ZipArchiveMode.Read, true))
            using (var stream = zip.GetEntry("manifest.pb").Open())
            {
                var prefix = new byte[4];
                stream.ReadExactly(prefix);
                Assert.Equal(new byte[] { 8, 1, 16, 65 }, prefix);
            }
            bytes.Position = 0;
            return ScenePackage.Read(bytes);
        }
    }

    [Fact]
    public void MaskedHumanChannelsStayAbsentAndSampleNeutralPoses()
    {
        var goals = Enumerable.Repeat(new SceneHumanGoal(Vector3.Zero, Quaternion.Identity), 4);
        var pose = new SceneHumanPose(Vector3.Zero, Quaternion.Identity, [0], goals);
        var curves = new[] { "T.x", "T.y", "T.z", "Q.x", "Q.y", "Q.z", "Q.w" }
            .Select(n => new AnimatorCurve("LeftHand" + n, [new AnimatorKey(0, n == "Q.w" ? 1 : 0, 0, 0)]))
            .ToArray();
        Assert.Throws<InvalidDataException>(() => new SceneHumanMotion(["Jaw Close"], [pose], curves.Skip(1)));
        var scene = new SceneDocument();
        scene.AddNode("rig", "Rig");
        scene.AddAnimation(new SceneAnimation("Masked", 0, 1, 1, []).WithHumanMotion(
            new SceneHumanMotion(["Jaw Close"], [pose, pose], curves)));
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Read, true))
        using (var stream = zip.GetEntry("manifest.pb").Open())
        {
            var prefix = new byte[4];
            stream.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 64 }, prefix);
        }
        bytes.Position = 0;
        var clip = ScenePackage.Read(bytes).Animations.Single();
        Assert.Equal(curves.Select(c => c.Name), clip.HumanMotion.SourceCurves.Select(c => c.Name));
        var sample = clip.SampleHumanPose(.25);
        Assert.Equal(Vector3.Zero, sample.BodyPosition);
        Assert.Equal(Quaternion.Identity, sample.BodyRotation);
        Assert.Equal(Quaternion.Identity, sample.GetGoal(HumanGoal.RightHand).Rotation);
    }

    [Fact]
    public void HumanSourceCurvesRoundTripAndDriveSubframes()
    {
        var pose = new SceneHumanPose(Vector3.Zero, Quaternion.Identity, [0]);
        var curves = new[] { "T.x", "T.y", "T.z", "Q.x", "Q.y", "Q.z", "Q.w" }
            .Select(n => new AnimatorCurve("Root" + n, [new AnimatorKey(0, n == "Q.w" ? 1 : 0, 0, 0)]))
            .ToList();
        Assert.Throws<InvalidDataException>(() => new SceneHumanMotion(["Left Index Spread"], [pose], curves.Skip(1)));
        Assert.Throws<InvalidDataException>(() => new SceneHumanMotion(["Left Index Spread"], [pose], curves.Append(curves[0])));
        curves.Add(new AnimatorCurve("LeftHand.Index.Spread", [
            new AnimatorKey(0, 0, 0, 4, 5, CurveWeights.Out, 0, .25f),
            new AnimatorKey(1, 0, -4, 0, 0, CurveWeights.In, .25f, 0)], CurveWrap.Default, CurveWrap.Once));
        var scene = new SceneDocument();
        scene.AddNode("rig", "Rig");
        scene.AddAnimation(new SceneAnimation("Grip", 0, 1, 1, []));
        scene.SetHumanMotion(0, new SceneHumanMotion(["Left Index Spread"], [pose, pose], curves));
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Read, true))
        using (var stream = zip.GetEntry("manifest.pb").Open())
        {
            var prefix = new byte[4];
            stream.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 35 }, prefix);
        }
        bytes.Position = 0;
        var clip = ScenePackage.Read(bytes).Animations.Single();
        Assert.Equal(.75f, clip.SampleHumanPose(.5).Muscles.Single());
        Assert.Equal(5, clip.HumanMotion.SourceCurves.Last().Keys.First().TangentMode);
        Assert.Equal(0, clip.SampleHumanPose(2).Muscles.Single());
    }

    [Fact]
    public void AnimatorCurveEvaluatesSteppedAndWrappedSegments()
    {
        var curve = new AnimatorCurve("Step", [
            new AnimatorKey(0, 1, 0, float.PositiveInfinity), new AnimatorKey(.5, 3, 0, 0),
            new AnimatorKey(1, 5, 0, 0)], CurveWrap.PingPong, CurveWrap.Loop);
        Assert.Equal(1, curve.Evaluate(.499));
        Assert.Equal(3, curve.Evaluate(.5));
        Assert.Equal(4, curve.Evaluate(-.75));
        Assert.Equal(4, curve.Evaluate(1.75));
        Assert.Throws<ArgumentOutOfRangeException>(() => curve.Evaluate(double.NaN));
    }

    [Fact]
    public void HumanGoalsRoundTripAndInterpolateThePartialFinalFrame()
    {
        var a = new SceneHumanGoal(Vector3.Zero, Quaternion.Identity);
        var b = new SceneHumanGoal(Vector3.UnitY, Quaternion.CreateFromAxisAngle(Vector3.UnitX, 1));
        SceneHumanPose Pose(params SceneHumanGoal[] goals) => new(Vector3.Zero, Quaternion.Identity, [0f], goals);
        var start = Pose(a, a, a, a);
        var end = Pose(a, a, b, a);
        var scene = new SceneDocument();
        scene.AddNode("rig", "Rig");
        scene.AddAnimation(new SceneAnimation("Reach", 0, .75, 2, []));
        scene.SetHumanMotion(0, new SceneHumanMotion(["Spine Front-Back"], [start, start, end]));
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Read, true))
        using (var stream = zip.GetEntry("manifest.pb").Open())
        {
            var prefix = new byte[4];
            stream.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 34 }, prefix);
        }
        bytes.Position = 0;
        var sample = ScenePackage.Read(bytes).Animations.Single().SampleHumanPose(.625);
        Assert.Equal(.5f, sample.GetGoal(HumanGoal.LeftHand).Position.Y);
        Assert.Equal(MathF.Sin(.25f), sample.GetGoal(HumanGoal.LeftHand).Rotation.X, 6);
        Assert.Equal(Vector3.Zero, sample.GetGoal(HumanGoal.RightHand).Position);
        Assert.Throws<ArgumentOutOfRangeException>(() => sample.GetGoal((HumanGoal)4));
        Assert.Throws<InvalidOperationException>(() => Pose().GetGoal(HumanGoal.LeftFoot));
        Assert.Throws<InvalidDataException>(() => new SceneHumanGoal(Vector3.Zero, default));
        Assert.Throws<InvalidDataException>(() => Pose(a, a, a, default));
        Assert.Throws<InvalidDataException>(() => Pose(a, a));
        Assert.Throws<InvalidDataException>(() => new SceneHumanMotion(["Spine Front-Back"], [start, Pose()]));
    }

    [Fact]
    public void HumanMotionRoundTripsNamedMusclesAndSamplesPartialFinalFrame()
    {
        var scene = new SceneDocument();
        scene.AddNode("rig", "Rig");
        var clip = new SceneAnimation("Move", 0, .75, 2, []).WithAdditiveReference(0);
        scene.AddAnimation(clip);
        var muscles = new[] { -1.5f, 0f };
        var first = new SceneHumanPose(Vector3.Zero, Quaternion.Identity, muscles);
        muscles[0] = 1.5f;
        var last = new SceneHumanPose(Vector3.UnitY, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1), muscles);
        scene.SetHumanMotion(0, new SceneHumanMotion(["Spine Front-Back", "Head Turn Left-Right"], [first, first, last]));
        Assert.Null(clip.HumanMotion);
        Assert.Same(scene.Animations[0], scene.Animations[0].AdditiveReference.Source);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Read, true))
        using (var stream = zip.GetEntry("manifest.pb").Open())
        {
            var prefix = new byte[4];
            stream.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 33 }, prefix);
        }
        bytes.Position = 0;
        var copy = Assert.Single(ScenePackage.Read(bytes).Animations);
        Assert.Same(copy, copy.AdditiveReference.Source);
        Assert.Equal("Spine Front-Back", copy.HumanMotion.MuscleNames[0]);
        Assert.Equal(-1.5f, copy.SampleHumanPose(-1).Muscles[0]);
        Assert.Equal(1.5f, copy.SampleHumanPose(2).Muscles[0]);
        var middle = copy.SampleHumanPose(.625);
        Assert.Equal(.5f, middle.BodyPosition.Y);
        Assert.Equal(MathF.Sin(.25f), middle.BodyRotation.Y, 6);
        Assert.Equal(0, middle.Muscles[0]);
        Assert.Throws<InvalidOperationException>(() => clip.SampleHumanPose(0));
        Assert.Throws<InvalidDataException>(() => new SceneHumanPose(Vector3.Zero, Quaternion.Identity, [float.NaN]));
        Assert.Throws<InvalidDataException>(() => new SceneHumanPose(Vector3.Zero, default, [0]));
        Assert.Throws<InvalidDataException>(() => new SceneHumanMotion(["a", "a"], [first]));
        Assert.Throws<InvalidDataException>(() => new SceneHumanMotion(["a"], [first]));
        Assert.Throws<InvalidDataException>(() => clip.WithHumanMotion(new SceneHumanMotion(["a", "b"], [first])));
    }

    [Fact]
    public void AdditiveClipsShareTheirSourceTakeAcrossPackageRoundTrips()
    {
        var scene = new SceneDocument();
        scene.AddNode("arm", "Arm");
        SceneTransformSample At(float x) => new SceneTransformSample(Vector3.UnitX * x, Quaternion.Identity, Vector3.One);
        var take = new SceneAnimation("Take", 1, 2, 1, [new TransformTrack("arm", [At(0), At(1), At(2)])]);
        var clip = new SceneAnimation("Slice", 2, 1, 1, [new TransformTrack("arm", [At(1), At(2)])]);
        scene.AddAnimation(clip.WithAdditiveReference(1.5, take));
        scene.AddAnimation(clip.WithAdditiveReference(0, take));
        scene.AddAnimation(clip.WithAdditiveReference(2.5));
        Assert.Null(clip.AdditiveReference);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Read, true))
        using (var stream = zip.GetEntry("manifest.pb").Open())
        {
            var prefix = new byte[4];
            stream.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 32 }, prefix);
        }
        bytes.Position = 0;
        var copy = ScenePackage.Read(bytes);
        var clips = copy.Animations;
        Assert.Equal(3, clips.Count);
        var first = clips[0].AdditiveReference;
        Assert.True(first.UsesPreview);
        Assert.Equal(1.5, first.Frame);
        Assert.Equal(1.5, first.Time);
        Assert.Equal(.5, first.SampleTime);
        Assert.Same(first.Source, clips[1].AdditiveReference.Source);
        Assert.Equal(-1, clips[1].AdditiveReference.SampleTime);
        Assert.Same(clips[2], clips[2].AdditiveReference.Source);
        Assert.False(clips[2].AdditiveReference.UsesPreview);
        Assert.Equal(.5, clips[2].AdditiveReference.Time);
        var layer = clips[0];
        var track = Assert.Single(layer.Transforms);
        Assert.Equal(At(4.75f), layer.SampleAdditive(track, 1, At(4), .5f));
        Assert.Throws<ArgumentOutOfRangeException>(() => layer.SampleAdditive(track, 1, At(4), float.NaN));
        Assert.Throws<InvalidDataException>(() => clip.WithAdditiveReference(double.NaN));
        Assert.Throws<InvalidDataException>(() => clip.WithAdditiveReference(0, layer));
        Assert.Throws<InvalidDataException>(() => clip.WithAdditiveReference(0, new SceneAnimation("Rate", 0, 1, 2, [])));
        var missing = new SceneAnimation("Other", 0, 0, 1, [new TransformTrack("other", [At(1)])]);
        copy.AddAnimation(clip.WithAdditiveReference(0, missing));
        Assert.Throws<InvalidDataException>(() => copy.Validate());
    }

    [Fact]
    public void MotionInterpolationUsesNeighbouringKeysWithoutChangingLocalTracks()
    {
        var keys = Enumerable.Range(0, 4).Select(i =>
        {
            var q = Quaternion.CreateFromAxisAngle(Vector3.UnitY, i * .2f);
            return new SceneTransformSample(Vector3.UnitX * (i * i), i % 2 == 0 ? q : -q, Vector3.One);
        }).ToArray();
        var local = new TransformTrack("arm", keys);
        var root = new TransformTrack("arm", keys);
        var clip = new SceneAnimation("Move", 0, 3, 1, [local], null, "Take", true, null, null,
            null, null, null, new SceneMotion("rig", root, null));
        Assert.Equal(2.5f, clip.Sample(local, 1.5).Position.X);
        Assert.Equal(2.25f, clip.Sample(root, 1.5).Position.X);
        Assert.Equal(.5f, clip.Sample(root, .5).Position.X);
        Assert.Equal(6.5f, clip.Sample(root, 2.5).Position.X);
        var expected = Quaternion.CreateFromAxisAngle(Vector3.UnitY, .3f);
        var actual = clip.Sample(root, 1.5).Rotation;
        Assert.Equal(1f, actual.Length(), 6);
        Assert.Equal(1f, Math.Abs(Quaternion.Dot(expected, actual)), 6);
    }

    [Fact]
    public void LoopPlaybackPreservesFlagsAndSeeksAcrossCycleBoundaries()
    {
        SceneAnimation Clip(bool loop, float offset, double duration = 2) =>
            new SceneAnimation("Cycle", 3, duration, 30, [], null, "Take", loop, null, null,
                null, null, null, null, null, true, offset);
        var scene = new SceneDocument();
        scene.AddNode("rig", "Rig");
        scene.AddAnimation(Clip(true, -.25f));
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Read, true))
        using (var stream = zip.GetEntry("manifest.pb").Open())
        {
            var prefix = new byte[4];
            stream.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 31 }, prefix);
        }
        bytes.Position = 0;
        var clip = Assert.Single(ScenePackage.Read(bytes).Animations);
        Assert.True(clip.LoopTime);
        Assert.True(clip.LoopPose);
        Assert.Equal(-.25f, clip.CycleOffset);
        Assert.Equal((1.5, 0L), clip.PlaybackTime(0));
        Assert.Equal((0d, 1L), clip.PlaybackTime(.5));
        Assert.Equal((1.5, -1L), clip.PlaybackTime(-2));
        Assert.Equal((.5, 3L), clip.PlaybackTime(5));
        Assert.Equal((2d, 0L), Clip(false, .25f).PlaybackTime(5));
        Assert.Equal((0d, 0L), Clip(true, .25f, 0).PlaybackTime(5));
        Assert.Throws<ArgumentOutOfRangeException>(() => clip.PlaybackTime(double.NaN));
        Assert.Throws<InvalidDataException>(() => Clip(true, float.PositiveInfinity));
    }

    [Fact]
    public void RootSettingsDistinguishAbsentFromExplicitlyClearedHeightReference()
    {
        var scene = new SceneDocument();
        scene.AddNode("rig", "Rig");
        scene.AddAnimation(new SceneAnimation("Default", 0, 1, 1, []));
        scene.AddAnimation(new SceneAnimation("Absolute", 0, 1, 1, [], null, "Take", false,
            null, null, null, null, null, null, new RootMotionSettings(keepOriginalPositionY: false)));
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Read, true))
        using (var stream = zip.GetEntry("manifest.pb").Open())
        {
            var prefix = new byte[4];
            stream.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 30 }, prefix);
        }
        bytes.Position = 0;
        var clips = ScenePackage.Read(bytes).Animations;
        Assert.True(clips[0].RootSettings.KeepOriginalPositionY);
        Assert.False(clips[1].RootSettings.KeepOriginalPositionY);
        Assert.Throws<InvalidDataException>(() => new RootMotionSettings(heightOffset: float.NaN));
        Assert.Throws<InvalidDataException>(() => new RootMotionSettings(rotationOffset: float.PositiveInfinity));
    }

    [Fact]
    public void MotionCurvesKeepSeparateSourcesAndValidateTheModelHierarchy()
    {
        var scene = new SceneDocument();
        scene.AddNode("rig", "Rig");
        scene.AddNode("arm", "Arm", "rig");
        scene.AddNode("tip", "Tip", "arm");
        var first = new SceneTransformSample(Vector3.UnitX, Quaternion.Identity, Vector3.One);
        var last = new SceneTransformSample(Vector3.UnitY, Quaternion.Identity, Vector3.One);
        var root = new TransformTrack("arm", [first, last]);
        var node = new TransformTrack("tip", [last, first]);
        SceneAnimation Clip(SceneMotion motion) => new SceneAnimation("Travel", 0, 1, 1, [root], null, "Take",
            false, null, null, null, null, null, motion);
        scene.AddAnimation(Clip(new SceneMotion("rig", root, node)));
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Read, true))
        using (var stream = zip.GetEntry("manifest.pb").Open())
        {
            var prefix = new byte[4];
            stream.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 29 }, prefix);
        }
        bytes.Position = 0;
        var copy = Assert.Single(ScenePackage.Read(bytes).Animations);
        Assert.Equal("rig", copy.Motion.RootId);
        Assert.Equal("arm", copy.Motion.Root.NodeId);
        Assert.Equal("tip", copy.Motion.Node.NodeId);
        Assert.Equal(new Vector3(.75f, .25f, 0), copy.Sample(copy.Motion.Root, .25).Position);
        Assert.Equal(new Vector3(.25f, .75f, 0), copy.Sample(copy.Motion.Node, .25).Position);
        Assert.Throws<InvalidDataException>(() => new SceneMotion("rig", null, null));
        Assert.Throws<InvalidDataException>(() => Clip(new SceneMotion("rig", new TransformTrack("arm", [first]), null)));
        var scaled = new SceneTransformSample(Vector3.Zero, Quaternion.Identity, Vector3.One * 2);
        Assert.Throws<InvalidDataException>(() => Clip(new SceneMotion("rig", null, new TransformTrack("tip", [first, scaled]))));
        scene.AddAnimation(Clip(new SceneMotion("tip", root, null)));
        Assert.Throws<InvalidDataException>(() => scene.Validate());
    }

    [Fact]
    public void AnimatorCurvePreservesWeightedAndSteppedKeys()
    {
        var curve = new AnimatorCurve("Gain", [
            new AnimatorKey(.75, 3, -2, 1, 0, CurveWeights.Both, .2f, .7f),
            new AnimatorKey(-.25, 1, 0, float.PositiveInfinity, 97)
        ], CurveWrap.Loop, CurveWrap.PingPong);
        var scene = new SceneDocument();
        scene.AddNode("body", "Body");
        scene.AddAnimation(new SceneAnimation("Motion", 2, 1, 30, [], null, "Take", false,
            null, null, null, null, [curve]));
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Read, true))
        using (var stream = zip.GetEntry("manifest.pb").Open())
        {
            var prefix = new byte[4];
            stream.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 28 }, prefix);
        }
        bytes.Position = 0;
        var copy = Assert.Single(Assert.Single(ScenePackage.Read(bytes).Animations).AnimatorCurves);
        Assert.Equal("Gain", copy.Name);
        Assert.Equal(CurveWrap.Loop, copy.PreWrap);
        Assert.Equal(CurveWrap.PingPong, copy.PostWrap);
        Assert.Equal(-.25, copy.Keys[0].Time);
        Assert.Equal(curve.Keys.ToArray(), copy.Keys.ToArray());
        Assert.Throws<InvalidDataException>(() => new AnimatorKey(0, 1, float.NaN, 0));
        Assert.Throws<InvalidDataException>(() => new AnimatorKey(0, 1, 0, 0, weights: (CurveWeights)4));
        Assert.Throws<InvalidDataException>(() => new AnimatorKey(double.PositiveInfinity, 1, 0, 0));
        Assert.Throws<InvalidDataException>(() => new AnimatorCurve("Bad", [], (CurveWrap)9));
        Assert.Throws<InvalidDataException>(() => new SceneAnimation("Short", 0, .5, 30, [], null, "Take", false,
            null, null, null, null, [curve]));
    }

    [Fact]
    public void ClipMaskPreservesWeightsBodyAndSource()
    {
        const string guid = "abcde67890abcdef1234567890abcdef";
        var body = Enumerable.Repeat(true, 13).ToArray();
        body[5] = false;
        var mask = new SceneAnimationMask(AnimationMaskMode.CopyFromOther, body,
            [("", 1), ("Arm", .001f), ("Arm/Tip", 0)], 31900000, guid);
        body[5] = true;
        var scene = new SceneDocument();
        scene.AddNode("body", "Body");
        scene.AddAnimation(new SceneAnimation("Clip", 0, 1, 30, [], null, "Motion", false, null, null, null, mask));
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Read, true))
        using (var stream = zip.GetEntry("manifest.pb").Open())
        {
            var prefix = new byte[4];
            stream.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 27 }, prefix);
        }
        bytes.Position = 0;
        var copy = Assert.Single(ScenePackage.Read(bytes).Animations).Mask;
        Assert.Equal(AnimationMaskMode.CopyFromOther, copy.Mode);
        Assert.False(copy.Body[5]);
        Assert.Equal(mask.Transforms.ToArray(), copy.Transforms.ToArray());
        Assert.Equal(guid, copy.Source.Guid);
        Assert.Equal(31900000, copy.Source.FileId);
        Assert.Equal(2, copy.Source.Type);
        Assert.Throws<InvalidDataException>(() => new SceneAnimationMask(mask.Mode, [], []));
        Assert.Throws<InvalidDataException>(() => new SceneAnimationMask(mask.Mode, body, [("Arm", float.NaN)]));
        Assert.Throws<InvalidDataException>(() => new SceneAnimationMask((AnimationMaskMode)42, body, []));
    }

    [Fact]
    public void EventsKeepOrderedPayloadsAndReferencesThroughPackage()
    {
        const string guid = "abcde67890abcdef1234567890abcdef";
        var scene = new SceneDocument();
        scene.AddNode("body", "Body");
        var events = new[]
        {
            new SceneAnimationEvent(.25, "One", "marker", -2.5f, -42, true, -9000000001, guid, 3),
            new SceneAnimationEvent(.25, "Two", objectFileId: 23),
            new SceneAnimationEvent(-.1, "Before")
        };
        scene.AddAnimation(new SceneAnimation("Clip", 2, .5, 30, [], null, "Motion", false, null, null, events));
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Read, true))
        using (var stream = zip.GetEntry("manifest.pb").Open())
        {
            var prefix = new byte[4];
            stream.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 26 }, prefix);
        }
        bytes.Position = 0;
        var copy = Assert.Single(ScenePackage.Read(bytes).Animations).Events;
        Assert.Equal(new[] { "Before", "One", "Two" }, copy.Select(e => e.FunctionName));
        Assert.Equal(-.1, copy[0].Time);
        Assert.Null(copy[0].ObjectParameter);
        Assert.Equal(.25, copy[1].Time);
        Assert.Equal("marker", copy[1].StringParameter);
        Assert.Equal(-2.5f, copy[1].FloatParameter);
        Assert.Equal(-42, copy[1].IntParameter);
        Assert.True(copy[1].DontRequireReceiver);
        Assert.Equal(-9000000001, copy[1].ObjectParameter.FileId);
        Assert.Equal(guid, copy[1].ObjectParameter.Guid);
        Assert.Equal(3, copy[1].ObjectParameter.Type);
        Assert.True(copy[2].ObjectParameter.IsLocal);
        Assert.Throws<InvalidDataException>(() => new SceneAnimationEvent(double.NaN, "Bad"));
        Assert.Throws<InvalidDataException>(() => new SceneAnimationEvent(0, "Bad", floatParameter: float.PositiveInfinity));
        Assert.Throws<InvalidDataException>(() => new SceneAnimationEvent(0, "Bad", objectGuid: guid));
        Assert.Throws<InvalidDataException>(() => new SceneAnimation("Clip", 0, .1, 30, [], null, "", false, null, null, events));
    }

    [Fact]
    public void ProjectionKeysPreserveSlopesAndUseTheActualFinalInterval()
    {
        static SceneAnimation Clip(int[] indices, float[] slopes) =>
            new("zoom", 0, 1.25, 2, [], null, "", false, null,
                [new PropertyTrack("cam", AnimatedProperty.CameraFieldOfView, [30, 50, 60], indices, slopes)]);
        var scene = new SceneDocument();
        scene.AddNode("cam", "Lens").Camera = new SceneCamera(false, false, .1f, 1000, 30, 5, 50,
            new Vector2(36, 24), Vector2.Zero, 10, CameraGateFit.None);
        scene.AddAnimation(Clip([0, 2, 3], [0, 8, 0]));
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Read, true))
        using (var stream = zip.GetEntry("manifest.pb").Open())
        {
            var prefix = new byte[4];
            stream.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 20 }, prefix);
        }
        bytes.Position = 0;
        var clip = Assert.Single(ScenePackage.Read(bytes).Animations);
        var track = Assert.Single(clip.Properties);
        Assert.Equal(new[] { 0, 2, 3 }, track.Frames);
        Assert.Equal(new float[] { 0, 8, 0 }, track.Slopes);
        Assert.Equal(30f, clip.Sample(track, -1));
        Assert.Equal(39f, clip.Sample(track, .5));
        Assert.Equal(50f, clip.Sample(track, 1));
        Assert.Equal(55.25f, clip.Sample(track, 1.125));
        Assert.Equal(60f, clip.Sample(track, 2));
        Assert.Throws<InvalidDataException>(() => Clip([0, 0, 3], [0, 8, 0]));
        Assert.Throws<InvalidDataException>(() => Clip([0, 1, 2], [0, 8, 0]));
        Assert.Throws<InvalidDataException>(() => Clip([0, 2, 3], [0, 8]));
        Assert.Throws<InvalidDataException>(() => Clip([0, 2, 3], [0, float.NaN, 0]));
    }

    [Fact]
    public void PropertyAnimationRoundTripsAndChecksEachComponentTarget()
    {
        static SceneAnimation Clip(params PropertyTrack[] tracks) =>
            new("pulse", 0, 1, 1, [], null, "", false, null, tracks);
        var brightness = new PropertyTrack("lamp", AnimatedProperty.LightIntensity, [1, 2]);
        var green = new PropertyTrack("lamp", AnimatedProperty.LightGreen, [.1f, .5f]);
        Assert.Throws<InvalidDataException>(() => Clip(brightness, brightness));
        Assert.Throws<InvalidDataException>(() => Clip(new PropertyTrack("lamp", AnimatedProperty.LightRange, [1])));
        Assert.Throws<InvalidDataException>(() => Clip(new PropertyTrack("lamp", AnimatedProperty.LightRed, [1, float.NaN])));
        Assert.Throws<InvalidDataException>(() => new PropertyTrack("lamp", (AnimatedProperty)99, [1, 2]));

        var scene = new SceneDocument();
        var node = scene.AddNode("lamp", "Lamp");
        scene.AddAnimation(Clip(brightness, green));
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        node.Light = new SceneLight(SceneLightKind.Point, Vector3.One, 1, 10, 45, false);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Read, true))
        using (var stream = zip.GetEntry("manifest.pb").Open())
        {
            var prefix = new byte[4];
            stream.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 19 }, prefix);
        }
        bytes.Position = 0;
        var copy = ScenePackage.Read(bytes);
        var clip = Assert.Single(copy.Animations);
        Assert.Equal(2, clip.Properties.Count);
        Assert.Equal(AnimatedProperty.LightIntensity, clip.Properties[0].Property);
        Assert.Equal(1.5f, clip.Sample(clip.Properties[0], .5));
        Assert.Equal(green.Samples, clip.Properties[1].Samples);
        copy.AddAnimation(new SceneAnimation("invalid", 0, 1, 1, [], null, "", false, null,
            [new PropertyTrack("lamp", AnimatedProperty.CameraFocalLength, [50, 60])]));
        Assert.Throws<InvalidDataException>(() => copy.Validate());
    }

    [Fact]
    public void VisibilityOnlyClipPreservesFractionalSamplesAndRequiresRenderer()
    {
        static SceneAnimation Clip(params VisibilityTrack[] tracks) =>
            new("blink", 0, 1, 1, [], null, "", false, tracks);
        var track = new VisibilityTrack("model", [0, .4f]);
        Assert.Throws<InvalidDataException>(() => Clip(track, track));
        Assert.Throws<InvalidDataException>(() => Clip(new VisibilityTrack("model", [0])));
        Assert.Throws<InvalidDataException>(() => Clip(new VisibilityTrack("model", [0, float.NaN])));
        var invalid = new SceneDocument();
        invalid.AddNode("model", "Model");
        invalid.AddAnimation(Clip(track));
        Assert.Throws<InvalidDataException>(() => invalid.Validate());

        var scene = new SceneDocument();
        AddModel(scene);
        scene.AddAnimation(Clip(track));
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Read, true))
        using (var stream = zip.GetEntry("manifest.pb").Open())
        {
            var prefix = new byte[4];
            stream.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 16 }, prefix);
        }
        bytes.Position = 0;
        var clip = Assert.Single(ScenePackage.Read(bytes).Animations);
        var restored = Assert.Single(clip.Visibility);
        Assert.Equal(track.NodeId, restored.NodeId);
        Assert.Equal(track.Samples, restored.Samples);
        Assert.Equal(.2f, clip.Sample(restored, .5));
    }

    [Theory]
    [InlineData(0, 24, 1)]
    [InlineData(1, 24, 25)]
    [InlineData(1.000000001, 24, 25)]
    [InlineData(1.25, 2, 4)]
    [InlineData(.000001, 2, 2)]
    public void SampleCountIncludesAnExplicitEnd(double duration, double rate, int count)
    {
        Assert.Equal(count, SceneAnimation.GetSampleCount(duration, rate));
    }

    [Fact]
    public void SamplingClampsAndInterpolatesTheShortFinalInterval()
    {
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        var transforms = new TransformTrack("model", [
            Pose(0), Pose(2), Pose(4), new SceneTransformSample(new Vector3(8, 0, 0), rotation, new Vector3(3))]);
        var shapes = new BlendShapeTrack("model", "smile", [0, 20, 40, 80]);
        var clip = new SceneAnimation("clip", 7, 1.25, 2, [transforms], [shapes]);

        Assert.Equal(4, clip.SampleCount);
        Assert.Equal(Vector3.Zero, clip.Sample(transforms, -10).Position);
        Assert.Equal(new Vector3(3, 0, 0), clip.Sample(transforms, .75).Position);
        var sample = clip.Sample(transforms, 1.125);
        Assert.Equal(new Vector3(6, 0, 0), sample.Position);
        Assert.Equal(new Vector3(2), sample.Scale);
        var rotated = Vector3.Transform(Vector3.UnitX, sample.Rotation);
        float half = MathF.Sqrt(.5f);
        Assert.InRange(Vector3.Distance(new Vector3(half, half, 0), rotated), 0, 1e-6f);
        Assert.Equal(rotation, clip.Sample(transforms, 1.25).Rotation);
        Assert.Equal(60f, clip.Sample(shapes, 1.125));
        Assert.Equal(80f, clip.Sample(shapes, 10));
    }

    [Fact]
    public void ExplicitClipPreservesSourceTakeAndLoopFlagWithoutWrappingSamples()
    {
        var scene = new SceneDocument();
        scene.AddNode("node", "Node");
        var track = new TransformTrack("node", [Pose(0), Pose(1)]);
        scene.AddAnimation(new SceneAnimation("Slice", 1.1, .1, 10, [track], null, "Motion", true));
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Read, true))
        using (var stream = zip.GetEntry("manifest.pb").Open())
        {
            var prefix = new byte[4];
            stream.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 14 }, prefix);
        }
        bytes.Position = 0;
        var clip = Assert.Single(ScenePackage.Read(bytes).Animations);
        Assert.Equal("Slice", clip.Name);
        Assert.Equal("Motion", clip.TakeName);
        Assert.True(clip.LoopTime);
        Assert.Equal(1.1, clip.StartTime);
        Assert.Equal(Pose(1).Position, clip.Sample(Assert.Single(clip.Transforms), .15).Position);
    }

    [Fact]
    public void ProtobufPreservesClipsAndDuplicateNames()
    {
        var scene = new SceneDocument();
        Assert.Empty(scene.Animations);
        var transforms = new TransformTrack("model", [Pose(0), Pose(1), Pose(2)]);
        var shapes = new BlendShapeTrack("model", "smile", [-5, 20, 150]);
        scene.AddAnimation(new SceneAnimation("take", -5, 1, 2, [transforms], [shapes]));
        scene.AddAnimation(new SceneAnimation("take", 5, 0, 30, [new TransformTrack("model", [Pose(3)])]));
        AddModel(scene);

        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Read, leaveOpen: true))
        using (var manifest = archive.GetEntry("manifest.pb")!.Open())
        {
            var prefix = new byte[4];
            manifest.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 10 }, prefix);
        }
        bytes.Position = 0;
        var copy = ScenePackage.Read(bytes);
        Assert.Equal(new[] { "take", "take" }, copy.Animations.Select(clip => clip.Name));
        var first = copy.Animations[0];
        Assert.Equal(-5d, first.StartTime);
        Assert.Equal(1d, first.Duration);
        Assert.Equal(2d, first.FrameRate);
        var restoredTransform = Assert.Single(first.Transforms);
        Assert.Equal("model", restoredTransform.NodeId);
        Assert.Equal(transforms.Samples.Select(s => s.Position), restoredTransform.Samples.Select(s => s.Position));
        Assert.Equal(transforms.Samples.Select(s => s.Rotation), restoredTransform.Samples.Select(s => s.Rotation));
        Assert.Equal(transforms.Samples.Select(s => s.Scale), restoredTransform.Samples.Select(s => s.Scale));
        var restoredShape = Assert.Single(first.BlendShapes);
        Assert.Equal("model", restoredShape.NodeId);
        Assert.Equal("smile", restoredShape.ShapeName);
        Assert.Equal(shapes.Samples, restoredShape.Samples);
        var second = copy.Animations[1];
        Assert.Equal(Pose(3).Position, second.Sample(Assert.Single(second.Transforms), 12).Position);
    }

    [Fact]
    public void RejectsInvalidTimingDuplicateTracksAndInvalidSamples()
    {
        Assert.Throws<InvalidDataException>(() => SceneAnimation.GetSampleCount(double.NaN, 24));
        Assert.Throws<InvalidDataException>(() => SceneAnimation.GetSampleCount(-1, 24));
        Assert.Throws<InvalidDataException>(() => SceneAnimation.GetSampleCount(1, 0));
        Assert.Throws<InvalidDataException>(() => SceneAnimation.GetSampleCount(1, double.PositiveInfinity));
        Assert.Throws<InvalidDataException>(() => SceneAnimation.GetSampleCount(1, int.MaxValue));
        Assert.Throws<InvalidDataException>(() => new SceneAnimation("clip", double.NaN, 0, 1, []));

        var transform = new TransformTrack("model", [Pose(0)]);
        var blend = new BlendShapeTrack("model", "smile", [0]);
        Assert.Throws<InvalidDataException>(() => new SceneAnimation("clip", 0, 1, 1, [transform]));
        Assert.Throws<InvalidDataException>(() => new SceneAnimation("clip", 0, 0, 1, [transform, transform]));
        Assert.Throws<InvalidDataException>(() => new SceneAnimation("clip", 0, 0, 1, [], [blend, blend]));
        Assert.Throws<InvalidDataException>(() => new SceneAnimation("clip", 0, 0, 1,
            [new TransformTrack("model", [new SceneTransformSample(Vector3.Zero, default, Vector3.One)])]));
        Assert.Throws<InvalidDataException>(() => new SceneAnimation("clip", 0, 0, 1, [],
            [new BlendShapeTrack("model", "smile", [float.NaN])]));
    }

    [Fact]
    public void DuplicateShapeTracksRoundTripWithSourceIdentityAndEffectiveBinding()
    {
        var scene = new SceneDocument();
        AddModel(scene);
        Vector3[] positions = [Vector3.Zero, Vector3.UnitY, Vector3.Zero];
        scene.Nodes.Single().SetDeformation([], [], [
            new("smile", 100, positions), new("smile", 1, 100, positions)]);
        var first = new BlendShapeTrack("model", "smile", [10, 30]);
        var second = new BlendShapeTrack("model", "smile", 1, [20, 80]);
        var preview = new SceneAnimation("source", 0, 1, 1, [], [first, second]);
        scene.AddAnimation(new SceneAnimation("clip", 0, 1, 1, [], [second, first]).WithAdditiveReference(0, preview));
        using var stream = new MemoryStream();
        ScenePackage.Write(stream, scene);
        stream.Position = 0;
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, true))
        using (var manifest = zip.GetEntry("manifest.pb")!.Open())
        {
            var prefix = new byte[4];
            manifest.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 38 }, prefix);
        }
        stream.Position = 0;
        var clip = ScenePackage.Read(stream).Animations.Single();
        Assert.Equal(new[] { 1, 0 }, clip.BlendShapes.Select(t => t.NameOccurrence));
        var active = Assert.Single(clip.EffectiveBlendShapes);
        Assert.Equal(1, active.NameOccurrence);
        Assert.Equal(50f, clip.Sample(active, .5));
        Assert.Equal(30f, clip.SampleAdditive(active, .5, 0, 1));
        Assert.Throws<InvalidDataException>(() => new SceneAnimation("invalid", 0, 1, 1, [], [second, second]));
        Assert.Throws<InvalidDataException>(() => new SceneAnimation("invalid", 0, 1, 1, [],
            [new BlendShapeTrack("model", "smile", -1, [0, 0])]));
        scene.AddAnimation(new SceneAnimation("unresolved", 0, 1, 1, [],
            [new BlendShapeTrack("model", "smile", 2, [0, 0])]));
        Assert.Throws<InvalidDataException>(() => scene.Validate());
    }

    [Fact]
    public void RejectsUnresolvedNodeAndBlendShapeTargets()
    {
        var scene = new SceneDocument();
        scene.AddAnimation(new SceneAnimation("clip", 0, 0, 1, [new TransformTrack("model", [Pose(0)])],
            [new BlendShapeTrack("model", "missing", [0])]));
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        AddModel(scene);
        Assert.Throws<InvalidDataException>(() => scene.Validate());
    }

    private static SceneTransformSample Pose(float x) =>
        new(new Vector3(x, 0, 0), Quaternion.Identity, Vector3.One);

    private static void AddModel(SceneDocument scene)
    {
        var node = scene.AddNode("model", "Model");
        node.MeshId = scene.AddMesh("mesh", [Vector3.Zero, Vector3.UnitY, Vector3.UnitX], [0, 1, 2]).Id;
        node.MaterialId = scene.AddMaterial("mat", Vector3.One).Id;
        node.SetDeformation([], [], [new SceneBlendFrame("smile", 100, [Vector3.Zero, Vector3.Zero, Vector3.Zero])]);
    }
}
