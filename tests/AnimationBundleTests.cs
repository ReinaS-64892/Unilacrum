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
        var keys = AnimationWriter.Keys(Keys(0, 1, 0, float.PositiveInfinity, 1, 2, 0, 1, 3, 6, -1, 0));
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
            Assert.Throws<InvalidDataException>(() => AnimationWriter.Keys(Keys(data)));
        Reject();
        Reject(1, 2, 3);
        Reject(float.PositiveInfinity, 1, 0, 0);
        Reject(0, float.NegativeInfinity, 0, 0);
        Reject(0, 1, float.NaN, 0);
        Reject(0, 1, 0, 0, 0, 1, 0, 0);
        Reject(1, 1, 0, 0, 0, 1, 0, 0);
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
        Assert.NotEqual(controller, plan.Link(Link("AvatarMask", "AvatarMask.2"), "AvatarMask"));
        Assert.Equal(0, plan.Link(Link("AvatarMask", ""), "AvatarMask"));
        var profile = new AvatarProfile(new("Example.dll", "Example", "Descriptor"),
            new("Example.dll", "Example", "Manager"), System.Numerics.Vector3.Zero);
        using var output = new MemoryStream();
        PrefabBundleWriter.Write(output, scene, "avatar", BundleTarget.StandaloneWindows64, BundleCompression.Lz4, profile);
        Assert.True(output.Length > 0);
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
}
