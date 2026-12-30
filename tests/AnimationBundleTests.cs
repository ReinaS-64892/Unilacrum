// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;
using F = Unilacrum.SnapshotField;

public class AnimationBundleTests
{
    static F Number(string name, int value) => F.Scalar(name, "int", value);
    static F Text(string name, string value) => F.Scalar(name, "string", value);
    static F Link(string type, string key) => F.Reference("data", "PPtr<" + type + ">", key);
    static F Keys(params float[] values)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        foreach (var value in values) writer.Write(value);
        return F.Scalar("keys", "float4[]", data.ToArray());
    }

    [Theory]
    [InlineData("", 0U)]
    [InlineData("Base Layer", 0x2d182308U)]
    [InlineData("Base Layer.Bright", 0x8289268eU)]
    [InlineData("Base Layer.Dim", 0xa97dfb7cU)]
    public void StateNamesMatchAnimatorIds(string text, uint expected) =>
        Assert.Equal(expected, AnimationWriter.Id(text));

    [Fact]
    public void KeyTuplesUseSecondsAndPreserveSteppedAndCurvedSegments()
    {
        var keys = AnimationSampling.Keys(Keys(0, 1, 0, float.PositiveInfinity, 1, 2, 0, 1, 3, 6, -1, 0));
        Assert.Equal((0f, 0f, 0f), keys[0].Coefficients(keys[1]));
        var (a, b, c) = keys[1].Coefficients(keys[2]);
        float Value(float t) => ((a * t + b) * t + c) * t + keys[1].Value;
        Assert.Equal(2, Value(0));
        Assert.Equal(4.5f, Value(1));
        Assert.Equal(6, Value(2));
        Assert.Equal(1, c);
        Assert.Equal(-1, 12 * a + 4 * b + c);
    }

    [Fact]
    public void RejectsInvalidAnimationKeys()
    {
        void Reject(params float[] data) =>
            Assert.Throws<InvalidDataException>(() => AnimationSampling.Keys(Keys(data)));
        Reject();
        Reject(1, 2, 3);
        Reject(float.PositiveInfinity, 1, 0, 0);
        Reject(0, float.NaN, 0, 0);
        Reject(0, float.NegativeInfinity, 0, 0);
        Reject(0, 1, float.NaN, 0);
        Reject(float.MinValue, 1, 0, 0);
        Reject(1, 1, 0, 0, 0, 1, 0, 0);
    }

    [Fact]
    public void CoincidentKeysPreserveBothSidesOfAJump()
    {
        // Unity's player keeps both records at t=1. The first ends the
        // incoming segment, the last starts the outgoing segment.
        var field = Keys(0, 1, 0, 0, 1, 3, 0, 0, 1, 7, 0, 0, 3, 9, 0, 0);
        var keys = AnimationSampling.Keys(field);
        int cursor = 0;
        Assert.Equal(2f, AnimationSampling.Sample(keys, ref cursor, .5f));
        Assert.Equal(7f, AnimationSampling.Sample(keys, ref cursor, 1f));
        Assert.Equal(8f, AnimationSampling.Sample(keys, ref cursor, 2f));

        var original = WithMaterialCurve("alternate").Roots.Single().Snapshots["AvatarClip.3"];
        var track = F.Group("data", "Curve", [
            Text("path", ""), Text("property", "m_Intensity"),
            F.Group("target", "Property", [Number("class", 108), Number("custom", 0),
                Number("attribute", 898800009), Text("script", "")]), field
        ]);
        var fields = original.Fields.Where(f => f.Name is not ("curves" or "materialCurves"))
            .Append(F.Group("curves", "vector", [track], "Curve"));
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        AnimationWriter.Clip(writer, new ObjectSnapshot(original.Key, original.TypeName, fields),
            _ => 0, new Dictionary<string, long>());
        using var expected = new MemoryStream();
        using var frame = new BinaryWriter(expected);
        frame.Write(1f);
        frame.Write(2);
        // Zero-duration segments use the same 0.0001 s minimum as
        // short segments. Both entries target channel zero.
        frame.Write(0); frame.Write(-8e12f); frame.Write(1.2e9f); frame.Write(0f); frame.Write(3f);
        frame.Write(0); frame.Write(-.5f); frame.Write(1.5f); frame.Write(0f); frame.Write(7f);
        Assert.True(output.ToArray().AsSpan().IndexOf(expected.ToArray()) >= 0);
    }

    [Fact]
    public void CoincidentBoundaryKeysSelectTheLastValueAtTheBoundary()
    {
        var keys = AnimationSampling.Keys(Keys(0, 1, 0, 0, 0, 3, 0, 0, 1, 7, 0, 0, 1, 9, 0, 0));
        int cursor = 0;
        Assert.Equal(1f, AnimationSampling.Sample(keys, ref cursor, -1f));
        Assert.Equal(3f, AnimationSampling.Sample(keys, ref cursor, 0f));
        Assert.Equal(5f, AnimationSampling.Sample(keys, ref cursor, .5f));
        Assert.Equal(9f, AnimationSampling.Sample(keys, ref cursor, 1f));
        var instant = AnimationSampling.Keys(Keys(0, 1, 0, 0, 0, 3, 0, 0, 0, 7, 0, 0, 0, 9, 0, 0));
        Assert.False(AnimationSampling.CanSample(instant, 3000));
        Assert.Equal(9f, AnimationSampling.Sample(instant, ref cursor, 0f));
    }

    [Fact]
    public void HiddenScaleIsAnExplicitConstantOnAllThreeAxes()
    {
        var clip = WithMaterialCurve("alternate").Roots.Single().Snapshots["AvatarClip.3"];
        var hidden = Keys(0, float.NaN, 0, 0);
        byte[] Write(F x, int attribute = 3, string property = "m_LocalScale")
        {
            var tracks = "xyz".Select(axis => F.Group("data", "Curve", [
                Text("path", "Bone"), Text("property", property + "." + axis),
                F.Group("target", "Property", [Number("class", 4), Number("custom", 0),
                    Number("attribute", attribute), Text("script", "")]),
                axis == 'x' ? x : hidden
            ]));
            var fields = clip.Fields.Where(f => f.Name is not ("curves" or "materialCurves"))
                .Append(F.Group("curves", "vector", tracks, "Curve"));
            using var result = new MemoryStream();
            using var writer = new BinaryWriter(result);
            AnimationWriter.Clip(writer, new ObjectSnapshot(clip.Key, clip.TypeName, fields),
                _ => 0, new Dictionary<string, long>());
            return result.ToArray();
        }
        var output = Write(hidden);
        using var expected = new MemoryStream();
        using var values = new BinaryWriter(expected);
        values.Write(3);
        for (int i = 0; i < 3; i++) values.Write(float.NaN);
        Assert.True(output.AsSpan().IndexOf(expected.ToArray()) >= 0);
        Write(Keys(0, float.NaN, 0, 0, 1, float.NaN, 0, 0));
        Assert.Throws<InvalidDataException>(() => Write(Keys(0, 1, 0, 0)));
        Assert.Throws<InvalidDataException>(() => Write(Keys(0, float.NaN, 0, 0, 1, 1, 0, 0)));
        Assert.Throws<InvalidDataException>(() => Write(Keys(0, float.NaN, 0, 1)));
        Assert.Throws<InvalidDataException>(() => Write(Keys(0, float.PositiveInfinity, 0, 0)));
        Assert.Throws<InvalidDataException>(() => Write(hidden, 1, "m_LocalPosition"));
        Assert.Throws<InvalidDataException>(() => Write(hidden, 3, "other"));
    }

    [Fact]
    public void ConstantTracksCompareEveryKeyToTheFirstAndKeepSteppedTangents()
    {
        bool Constant(params float[] data) => AnimationSampling.IsConstant(AnimationSampling.Keys(Keys(data)));
        Assert.True(Constant(.5f, 1, 0, 0));
        Assert.True(Constant(0, 0, -1e-6f, 0, .5f, 1e-6f, 0, 0, 1, -1e-6f, 0, 1e-6f));
        Assert.False(Constant(0, 0, 0, 0, .5f, .9e-6f, 0, 0, 1, 1.8e-6f, 0, 0));
        Assert.False(Constant(0, 1, 0, float.PositiveInfinity, 1, 1, float.PositiveInfinity, 0));
        Assert.False(Constant(0, 1, 0, 0, 1, 1, 0, -1.01e-6f));
    }

    [Fact]
    public void ConstantTransformTracksUseVectorLengthsForValuesAndTangents()
    {
        var offset = AnimationSampling.Keys(Keys(0, 0, 0, 0, 1, .7e-6f, 0, 0));
        var tangent = AnimationSampling.Keys(Keys(0, 0, 0, .8e-6f, 1, 0, 0, 0));
        Assert.True(AnimationSampling.IsConstant(offset, offset, tangent));
        Assert.False(AnimationSampling.IsConstant(offset, offset, offset));
        Assert.False(AnimationSampling.IsConstant(offset, tangent, tangent));
    }

    [Fact]
    public void RetainsPlayerPrecisionOnLinearMuscleSegments()
    {
        var keys = AnimationSampling.Keys(Keys(0, .1f, 0, -.2f, 1, -.1f, -.2f, 0));
        Assert.Equal((0f, -2.9802322e-8f, -.2f), keys[0].Coefficients(keys[1]));
        var unequal = AnimationSampling.Keys(Keys(0, .5f, 0, -.3f, 1, .2f, -.3f, 0));
        Assert.Equal((0f, 0f, -.3f), unequal[0].Coefficients(unequal[1]));
        var sampled = AnimationSampling.Keys(Keys(0, 0, 0, 0, 1f / 30, .16589613f, 0, 0));
        Assert.Equal((-8958.39f, 447.91953f, 0f), sampled[0].Coefficients(sampled[1]));
        var close = AnimationSampling.Keys(Keys(0, 0, 0, 2, .00001f, 1, 1, 0));
        var limit = AnimationSampling.Keys(Keys(0, 0, 0, 2, .0001f, 1, 1, 0));
        Assert.Equal(limit[0].Coefficients(limit[1]), close[0].Coefficients(close[1]));
    }

    [Fact]
    public void DenseTracksRequireEnoughKeysAndKeepSubframeOrSteppedTimingInTheStream()
    {
        bool CanSample(float end, float slope = 0) =>
            AnimationSampling.CanSample(AnimationSampling.Keys(Keys(0, 0, 0, slope, end, 1, 0, 0)), 8);
        Assert.True(CanSample(.125f));
        Assert.True(CanSample(.1246f));
        Assert.False(CanSample(.1244f));
        Assert.True(CanSample(14f / 8));
        Assert.False(CanSample(14.01f / 8));
        Assert.False(CanSample(.125f, float.PositiveInfinity));
        Assert.False(AnimationSampling.Fits(int.MaxValue, 4));
    }

    [Fact]
    public void LastMaterialKeyOccupiesOneFrameBeforeRoundingTheClipSpan()
    {
        float end = AnimationSampling.MaterialEnd(.42f, 30);
        Assert.Equal(15, AnimationSampling.FrameCount(0, end, 30));
        Assert.Equal(21, AnimationSampling.FrameCount(-.2f, end, 30));
        // At a non-zero origin the rounded duration can be just under one frame.
        Assert.Equal(2, AnimationSampling.FrameCount(.21f, AnimationSampling.MaterialEnd(.21f, 30), 30));
    }

    [Fact]
    public void DenseMotionInterpolatesBetweenSamplesOnTheClipsOriginalGrid()
    {
        var keys = AnimationSampling.Keys(Keys(.25f, 0, 0, 0, .75f, 1, 0, 0));
        int count = AnimationSampling.FrameCount(.25f, .75f, 4);
        Assert.Equal(4, count);
        float At(float time) => AnimationSampling.SampledValue(keys, time, .25f, 4, count);
        int index = 0;
        Assert.Equal(.15625f, AnimationSampling.Sample(keys, ref index, .375f));
        Assert.Equal(0, At(0));
        Assert.Equal(.25f, At(.375f));
        Assert.Equal(.75f, At(.625f));
        Assert.Equal(1, At(2));
        Assert.Equal(3, AnimationSampling.FrameCount(.25f, .74f, 4));
    }

    static SceneDocument Scene()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Avatar");
        root.AddSnapshot(new ObjectSnapshot("AvatarPlayback", "PlayableLayers", [
            F.Scalar("customExpressions", "bool", false), F.Scalar("customizeAnimationLayers", "bool", false),
            F.Reference("controller", "PPtr<RuntimeAnimatorController>", "AvatarController.1")
        ]));
        root.AddSnapshot(new ObjectSnapshot("AvatarController.1", "AnimatorController", [
            Text("name", "Idle"), F.Group("parameters", "vector", [], "Parameter"),
            F.Group("layers", "vector", [F.Group("data", "Layer", [
                Text("name", "Base Layer"), Number("mode", 0), F.Scalar("weight", "float", 1f),
                F.Scalar("ik", "bool", false), F.Reference("mask", "PPtr<AvatarMask>", "AvatarMask.2"),
                F.Group("states", "vector", [], "State"),
                F.Group("machines", "vector", [F.Group("data", "Machine", [
                    Text("path", "Base Layer"), Number("parent", -1), Number("default", -1),
                    F.Group("entry", "vector", [], "Transition"), F.Group("exit", "vector", [], "Transition"),
                    F.Group("any", "vector", [], "Transition"), F.Group("behaviours", "vector", [], "PPtr<StateMachineBehaviour>")
                ])], "Machine")
            ])], "Layer")
        ]));
        root.AddSnapshot(new ObjectSnapshot("AvatarMask.2", "AvatarMask", [
            Text("name", "Mask"), F.Group("body", "vector",
                Enumerable.Range(0, 13).Select(i => F.Scalar("data", "bool", i != 4)), "bool"),
            F.Group("transforms", "vector", [], "TransformMask")
        ]));
        return scene;
    }

    [Fact]
    public void ControllerAndMaskSurviveTheScenePackageAndWriteWithoutUnity()
    {
        using var memory = new MemoryStream();
        ScenePackage.Write(memory, Scene());
        memory.Position = 0;
        var scene = ScenePackage.Read(memory);
        var plan = new PrefabPlan(scene, BundleTarget.StandaloneWindows64, true).Playback;
        long controller = plan.Link(Link("RuntimeAnimatorController", "AvatarController.1"), "RuntimeAnimatorController");
        Assert.Equal(controller, plan.Link(Link("$RuntimeAnimatorController", "AvatarController.1"), "$RuntimeAnimatorController"));
        var mask = Link("AvatarMask", "AvatarMask.2");
        Assert.Equal("Mask", plan.Find(mask, "AvatarMask")!.Data["name"].GetValue<string>());
        Assert.DoesNotContain(plan.All, item => item.ClassId == 319);
        Assert.Throws<InvalidDataException>(() => plan.Link(mask, "AvatarMask"));
        Assert.Equal(0, plan.Link(Link("AvatarMask", ""), "AvatarMask"));
        var profile = new AvatarProfile(new("Example.dll", "Example", "Descriptor"),
            new("Example.dll", "Example", "Manager"), System.Numerics.Vector3.Zero);
        using var output = new MemoryStream();
        PrefabBundleWriter.Write(output, scene, "avatar", BundleTarget.StandaloneWindows64, BundleCompression.Lz4, profile);
        Assert.True(output.Length > 0);
    }

    [Fact]
    public void AllocatesOneMaskWhenTheControllerAndDescriptorShareIt()
    {
        var scene = Scene();
        var mask = F.Reference("mask", "PPtr<$AvatarMask>", "AvatarMask.2");
        var layers = F.Group("baseAnimationLayers", "vector",
            [F.Group("data", "CustomAnimLayer", [mask])], "CustomAnimLayer");
        scene.Roots.Single().AddSnapshot(new ObjectSnapshot("AvatarDescriptor", "VRCAvatarDescriptor", [layers]));
        var plan = new PrefabPlan(scene, BundleTarget.StandaloneWindows64, true).Playback;
        var asset = Assert.Single(plan.All, item => item.ClassId == 319);
        Assert.Equal(asset.Path, plan.Link(mask, "$AvatarMask"));
        Assert.Same(asset, plan.Find(Link("AvatarMask", "AvatarMask.2"), "AvatarMask"));
    }

    [Fact]
    public void RejectsBrokenOrMistypedReferencesAndUnlistedScripts()
    {
        var scene = Scene();
        var plan = new PrefabPlan(scene, BundleTarget.StandaloneWindows64, true).Playback;
        Assert.Throws<InvalidDataException>(() => plan.Find(Link("AvatarMask", "AvatarMask.3"), "AvatarMask"));
        Assert.Throws<InvalidDataException>(() => plan.Find(Link("AvatarMask", "AvatarController.1"), "AvatarMask"));
        Assert.Throws<InvalidDataException>(() => plan.Find(Link("AnimationClip", "AvatarMask.2"), "AvatarMask"));
        Assert.Throws<InvalidDataException>(() => plan.Find(Text("data", ""), "AnimatorController"));
        scene.Roots.Single().AddSnapshot(new ObjectSnapshot("AvatarBehaviour.3", "Unknown", [], "Example", "Other.dll"));
        Assert.Throws<InvalidDataException>(() => new PrefabPlan(scene, BundleTarget.StandaloneWindows64, true));
    }

    static SceneDocument WithMaterialCurve(string id, float second = .25f, int slot = 1)
    {
        var scene = Scene();
        scene.AddTexture("extra", "Extra", 1, 1, [100, 200, 50, 255]);
        scene.AddMaterial("alternate", Vector3.One, [
            new SceneTextureBinding("extra", "DiffuseColor", "", "UV0", Matrix3x2.Identity, embedded: true)
        ]);
        F Frame(float time, string key) => F.Group("data", "MaterialKey", [
            F.Scalar("time", "float", time), F.Reference("material", "PPtr<Material>", key)
        ]);
        F track = F.Group("data", "MaterialCurve", [
            Text("path", "Body"), Text("property", "m_Materials.Array.data[1]"),
            F.Group("target", "Property", [
                Number("class", 25), Number("custom", 21), Number("attribute", slot), Text("script", "")
            ]),
            F.Group("frames", "vector", [Frame(0, id), Frame(second, ""), Frame(.75f, id)], "MaterialKey")
        ]);
        var fields = new List<F> {
            Text("name", "Options"), F.Scalar("rate", "float", 30f), Number("wrap", 0),
            F.Group("bounds", "vector", Enumerable.Repeat(F.Scalar("data", "float", 0f), 6), "float"),
            F.Group("curves", "vector", [], "Curve"), F.Group("materialCurves", "vector", [track], "MaterialCurve")
        };
        foreach (string name in new[] { "start", "stop", "orientation", "level", "cycle" })
            fields.Add(F.Scalar(name, "float", name == "stop" ? 1f : 0f));
        foreach (string name in new[] { "mirror", "loop", "blend", "blendOrientation", "blendY", "blendXZ",
            "keepOrientation", "keepY", "keepXZ", "feet", "generic", "motion" })
            fields.Add(F.Scalar(name, "bool", false));
        scene.Roots.Single().AddSnapshot(new ObjectSnapshot("AvatarClip.3", "AnimationClip", fields));
        return scene;
    }

    [Fact]
    public void ControllerTablePreservesRepeatedReferencesAndValidatesTheirTarget()
    {
        var scene = WithMaterialCurve("alternate");
        var plan = new PrefabPlan(scene, BundleTarget.StandaloneWindows64, true).Playback;
        var data = scene.Roots.Single().Snapshots["AvatarController.1"];
        long Length(params F[] clips)
        {
            var controller = new ObjectSnapshot(data.Key, data.TypeName,
                data.Fields.Append(F.Group("clips", "vector", clips, "PPtr<AnimationClip>")));
            using var output = new MemoryStream();
            using var writer = new BinaryWriter(output);
            AnimationWriter.Controller(writer, controller, plan);
            return output.Length;
        }
        var clip = Link("AnimationClip", "AvatarClip.3");
        Assert.Equal(Length() + 24, Length(clip, clip));
        Assert.Throws<InvalidDataException>(() => Length(Link("AnimationClip", "AvatarMask.2")));
        Assert.Throws<InvalidDataException>(() => Length(Link("AnimationClip", "")));
    }

    [Fact]
    public void WritesExplicitClipQualityAndKeepsLegacyDefault()
    {
        var data = WithMaterialCurve("alternate").Roots.Single().Snapshots["AvatarClip.3"];
        byte[] Write(bool? highQuality)
        {
            var fields = data.Fields.ToList();
            if (highQuality.HasValue)
                fields.Add(F.Scalar("m_UseHighQualityCurve", "bool", highQuality.Value));
            using var output = new MemoryStream();
            using var writer = new BinaryWriter(output);
            AnimationWriter.Clip(writer, new ObjectSnapshot(data.Key, data.TypeName, fields),
                _ => 0, new Dictionary<string, long> { ["alternate"] = 1 });
            return output.ToArray();
        }
        var expected = Write(null);
        Assert.Equal(expected, Write(true));
        // Aligned "Options" string, then legacy, compressed and high quality.
        Assert.Equal(1, expected[14]);
        expected[14] = 0;
        Assert.Equal(expected, Write(false));
    }

    [Fact]
    public void ValidatesMotionSamplesAndKeepsACurveFreeClipEmpty()
    {
        var original = WithMaterialCurve("alternate").Roots.Single().Snapshots["AvatarClip.3"];
        var fields = original.Fields.Where(f => f.Name is not ("curves" or "materialCurves"))
            .Append(F.Group("curves", "vector", [], "Curve"));
        byte[] Write(params F[] settings)
        {
            var clip = new ObjectSnapshot(original.Key, original.TypeName, settings.Length == 0
                ? fields : fields.Append(F.Group("motionSettings", "Motion", settings)));
            using var output = new MemoryStream();
            using var writer = new BinaryWriter(output);
            AnimationWriter.Clip(writer, clip, _ => 0, new Dictionary<string, long>());
            return output.ToArray();
        }
        F Pose(string name, params float[] parts) =>
            F.Group(name, "vector", parts.Select(v => F.Scalar("data", "float", v)), "float");
        var speed = F.Scalar("m_AverageAngularSpeed", "float", 0f);
        var empty = Write();
        // Name, aligned flags, seven empty editor curve lists, rate, wrap and bounds.
        Assert.Equal(0, BitConverter.ToInt32(empty, 76));
        Assert.Equal(empty, Write(Pose("m_RootX", 0, 0, 0, 0, 0, 0, 1), speed));
        Assert.NotEqual(empty, Write(Pose("m_StopX", 1, 2, 3, 0, 0, 0, 1), speed));
        Assert.Throws<InvalidDataException>(() => Write(Pose("m_StartX", 0, 1), speed));
        Assert.Throws<InvalidDataException>(() => Write(Pose("m_AverageSpeed", 0, float.NaN, 0), speed));
        Assert.Throws<InvalidDataException>(() => Write(Pose("m_GoalArray[2]", 1, 2, 3), speed));
    }

    [Fact]
    public void WritesCapturedMuscleDeltasOnlyOnHumanoidChannels()
    {
        var data = WithMaterialCurve("alternate").Roots.Single().Snapshots["AvatarClip.3"];
        byte[] Write(int index, float delta, int type = 95, bool sample = false, bool? human = null)
        {
            F track = F.Group("data", "Curve", [
                Text("path", ""), Text("property", "Left Arm Down-Up"),
                F.Group("target", "Property", [
                    Number("class", type), Number("custom", 8), Number("attribute", 81), Text("script", "")
                ]),
                Keys(0, .1f, 0, -.2f, sample ? .1f : 1, -.1f, -.2f, 0),
                F.Group("muscle", "Muscle", [Number("index", index), F.Scalar("delta", "float", delta)])
            ]);
            var fields = data.Fields.Where(f => f.Name is not ("curves" or "materialCurves"))
                .Append(F.Scalar("m_UseHighQualityCurve", "bool", !sample))
                .Append(F.Group("curves", "vector", [track], "Curve"));
            if (human.HasValue) fields = fields.Append(F.Scalar("humanMotion", "bool", human.Value));
            var clip = new ObjectSnapshot(data.Key, data.TypeName, fields);
            using var output = new MemoryStream();
            using var writer = new BinaryWriter(output);
            AnimationWriter.Clip(writer, clip, _ => 0, new Dictionary<string, long>());
            return output.ToArray();
        }
        Assert.NotEqual(Write(39, 0), Write(39, .2f));
        Assert.Equal(Write(39, 0, sample: true), Write(39, .2f, sample: true));
        Assert.Throws<InvalidDataException>(() => Write(39, float.NaN, sample: true));
        Assert.Throws<InvalidDataException>(() => Write(38, 0));
        Assert.Throws<InvalidDataException>(() => Write(95, 0));
        Assert.Throws<InvalidDataException>(() => Write(39, float.NaN));
        Assert.Throws<InvalidDataException>(() => Write(39, 0, 137));

        // The root and four IK goal deltas conjugate the quaternion
        // vector part, including when the rotation is the identity.
        var expected = Write(39, 0, human: false);
        foreach (int offset in new[] { 92, 164, 228, 292, 356 })
            for (int i = 0; i < 3; i++) expected[offset + i * 4 + 3] = 0x80;
        Assert.Equal(expected, Write(39, 0, human: true));
        Assert.Equal(expected, Write(39, 0)); // Legacy capture with a muscle binding
    }

    [Fact]
    public void WritesTrimmedCurveEndpointsAndTranslationDeltas()
    {
        var data = WithMaterialCurve("alternate").Roots.Single().Snapshots["AvatarClip.3"];
        byte[] Write(float? first, float last = .25f, float end = 1f, float begin = 0f, float stop = 1f,
            bool highQuality = true)
        {
            var track = new List<F> {
                Text("path", ""), Text("property", "SpineTDOF.y"),
                F.Group("target", "Property", [
                    Number("class", 95), Number("custom", 8), Number("attribute", 138), Text("script", "")
                ]),
                Keys(begin, 0, 0, .25f, end, .25f, .25f, 0)
            };
            if (first.HasValue)
                track.Add(F.Group("range", "CurveRange", [
                    F.Scalar("start", "float", first.Value), F.Scalar("stop", "float", last)
                ]));
            var clip = new ObjectSnapshot(data.Key, data.TypeName,
                data.Fields.Where(f => f.Name is not ("curves" or "materialCurves" or "stop"))
                    .Append(F.Scalar("m_UseHighQualityCurve", "bool", highQuality))
                    .Append(F.Scalar("stop", "float", stop))
                    .Append(F.Group("curves", "vector", [F.Group("data", "Curve", track)], "Curve")));
            using var output = new MemoryStream();
            using var writer = new BinaryWriter(output);
            AnimationWriter.Clip(writer, clip, _ => 0, new Dictionary<string, long>());
            return output.ToArray();
        }
        var original = Write(null);
        Assert.Equal(original, Write(0));
        var trimmed = Write(.0625f, .1875f);
        // Only the translation delta and the two endpoints should change.
        var words = Enumerable.Range(0, trimmed.Length / 4).Select(i => i * 4)
            .Where(i => BitConverter.ToInt32(original, i) != BitConverter.ToInt32(trimmed, i));
        Assert.Equal(new[] { -.125f, .0625f, .1875f }, words.Select(i => BitConverter.ToSingle(trimmed, i)));
        // A dense track replaces three streamed records with five samples.
        var shortClip = Write(null, end: .1f, stop: .05f);
        var dense = Write(null, end: .1f, stop: .05f, highQuality: false);
        Assert.Equal(shortClip.Length - (3 * 7 - 5) * sizeof(float), dense.Length);
        Assert.Equal(dense, Write(.0625f, .1875f, end: .1f, stop: .05f, highQuality: false));
        Assert.NotEqual(shortClip, Write(.0625f, .1875f, end: .1f, stop: .05f));
        Assert.Equal(original.Length, Write(null, highQuality: false).Length);
        Assert.Throws<InvalidDataException>(() => Write(float.NaN));
        Assert.Throws<InvalidDataException>(() => Write(null, end: float.MaxValue));
        // With all keys before zero the player keeps start = 0 and stops at the last key.
        Assert.NotEmpty(Write(null, begin: -1, end: -.5f, stop: -.5f));
        Assert.Throws<InvalidDataException>(() => Write(null, stop: -.5f));
        Assert.Throws<InvalidDataException>(() => Write(null, begin: -1, end: -.5f, stop: -.25f));
    }

    [Fact]
    public void PlansMaterialsAndImagesUsedOnlyInAnimationAndSupportsNullAndRepeatedKeys()
    {
        var scene = WithMaterialCurve("alternate");
        var plan = new PrefabPlan(scene, BundleTarget.StandaloneWindows64, true);
        Assert.Equal("alternate", Assert.Single(plan.Materials).Key);
        Assert.Equal("extra", Assert.Single(plan.Textures).Key);
        Assert.Equal(3, plan.Playback.AnimatedMaterials().Count());
        using var output = new MemoryStream();
        PrefabBundleWriter.Write(output, scene, "avatar", BundleTarget.StandaloneWindows64, BundleCompression.Lz4,
            new AvatarProfile(new("Example.dll", "Example", "Descriptor"),
                new("Example.dll", "Example", "Manager"), Vector3.Zero));
        Assert.True(output.Length > 0);
    }

    [Theory]
    [InlineData("missing", .25f, 1)]
    [InlineData("extra", .25f, 1)]
    [InlineData("alternate", 0f, 1)]
    [InlineData("alternate", .25f, 2)]
    public void InvalidMaterialCurvesDoNotProducePartialBundles(string id, float time, int slot)
    {
        using var output = new MemoryStream();
        var scene = WithMaterialCurve(id, time, slot);
        Assert.Throws<InvalidDataException>(() => PrefabBundleWriter.Write(output, scene, "avatar",
            BundleTarget.StandaloneWindows64, BundleCompression.None,
            new AvatarProfile(new("Example.dll", "Example", "Descriptor"),
                new("Example.dll", "Example", "Manager"), Vector3.Zero)));
        Assert.Equal(0, output.Length);
    }
}
