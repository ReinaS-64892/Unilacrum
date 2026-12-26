using System.Numerics;
using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;
using F = Unilacrum.SnapshotField;

public class AvatarSerializationTests
{
    static readonly AvatarProfile Profile = new(new("Example.dll", "Example", "Descriptor"),
        new("Example.dll", "Example", "Manager"), new Vector3(0, 1, 0));

    static ObjectSnapshot Descriptor(params F[] fields) => new("AvatarDescriptor", "Descriptor", fields);
    static ObjectSnapshot Pipeline(params F[] fields) => new("PipelineManager", "Manager", fields);

    static AvatarScriptData Project(SceneNode root)
    {
        long first = 1;
        return AvatarScriptData.Descriptor(Profile, root, new PlaybackPlan(root, ref first));
    }

    [Fact]
    public void DescribesNestedScriptLayoutsEvenForDefaultsAndEmptyCollections()
    {
        var descriptor = ComponentLayout.DescriptorFields().ToArray();
        var pipeline = ComponentLayout.PipelineFields().ToArray();
        var bone = ComponentLayout.For(new ObjectSnapshot("AvatarComponent.0", "VRCPhysBone",
            [F.Scalar("foldout_transforms", "bool", false)],
            "VRC.SDK3.Dynamics.PhysBone.Components", "VRC.SDK3.Dynamics.PhysBone.dll"));
        Assert.Equal(49, descriptor.Length);
        Assert.Equal(6, pipeline.Length);
        Assert.Equal(60, bone.Fields.Length);
        Assert.Equal(642, TypeTree.Create(114, rootFields: descriptor).NodeCount);
        Assert.Equal(24, TypeTree.Create(114, rootFields: pipeline).NodeCount);
        Assert.Equal(312, TypeTree.Create(114, bone).NodeCount);
    }

    [Fact]
    public void BeaconDefaultsMatchSdkDescriptorPayloadAndFullTree()
    {
        var root = new SceneDocument().CreateGameObject("Beacon");
        var profile = new AvatarProfile(Profile.Descriptor, Profile.Pipeline, new Vector3(0, 1.4f, .2f));
        long first = 1;
        var data = AvatarScriptData.Descriptor(profile, root, new PlaybackPlan(root, ref first));
        Assert.Equal(49, data.Fields.Length);
        var tree = TypeTree.Create(114, rootFields: data.Fields);
        Assert.Equal(642, tree.NodeCount);
        Assert.Equal("5298CA291231E071B2832199047EB777", Convert.ToHexString(tree.StructureHash));

        // SDK 3.11.0-beta.3 Beacon, excluding the 32-byte MonoBehaviour header.
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        foreach (var field in data.Fields)
            field.Encode(writer, data.Values[field.Name], reference =>
            {
                Assert.Equal("", reference.Value);
                return 0;
            });
        Assert.Equal(1636, stream.Length);
        Assert.Equal("DDB043E3C090A8475F21793BC9ACE3D40FA0BD705913939A81E8E6B2907EA9F3",
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream.ToArray())));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Parameters")]
    public void DistinguishesMissingAndExplicitScriptableAssetNames(string name)
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Avatar");
        root.AddSnapshot(new ObjectSnapshot("AvatarPlayback", "PlayableLayers",
            [F.Reference("controller", "PPtr<RuntimeAnimatorController>", "")]));
        var fields = new List<F> { F.Scalar("m_Enabled", "bool", true) };
        if (name != null) fields.Add(F.Scalar("m_Name", "string", name));
        fields.Add(F.Scalar("isEmpty", "bool", true));
        fields.Add(F.Group("parameters", "Parameter", [], "Parameter"));
        root.AddSnapshot(new ObjectSnapshot("AvatarExpressions.0", "VRCExpressionParameters", fields,
            "VRC.SDK3.Avatars.ScriptableObjects", "VRCSDK3A.dll"));
        long next = 1;
        Assert.Equal(name, Assert.Single(new PlaybackPlan(root, ref next).All).ScriptName);
        using var output = new MemoryStream();
        PrefabBundleWriter.Write(output, scene, "avatar", BundleTarget.StandaloneWindows64, BundleCompression.None, Profile);
        Assert.True(output.Length > 0);
    }

    [Fact]
    public void PreservesVersionFieldsAndDisabledSettingsInPlayerOrder()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Avatar");
        root.AddSnapshot(Descriptor(
            F.Scalar("sdkVersion", "string", "fixture SDK"),
            F.Scalar("m_Enabled", "bool", false),
            F.Scalar("unityVersion", "string", "fixture Unity"),
            F.Scalar("Name", "string", "Fixture"),
            F.Scalar("ScaleIPD", "bool", false),
            F.Scalar("enableFaceTracking", "bool", false),
            F.Group("faceTrackingBlendshapesSetList", "FaceTrackingBlendshapesSet", [], "FaceTrackingBlendshapesSet"),
            F.Scalar("visemeDampenAmount", "float", .625f)));
        using var stream = new MemoryStream();
        ScenePackage.Write(stream, scene);
        stream.Position = 0;
        var data = Project(ScenePackage.Read(stream).Roots.Single());
        Assert.False(data.Enabled);
        Assert.Equal(49, data.Fields.Length);
        Assert.Equal("fixture SDK", data.Values["sdkVersion"].Value);
        Assert.Equal("fixture Unity", data.Values["unityVersion"].Value);
        Assert.Equal("Fixture", data.Values["Name"].Value);
        Assert.False(data.Values["ScaleIPD"].GetValue<bool>());
        Assert.Equal(.625f, data.Values["visemeDampenAmount"].Value);
        var layout = data.Fields.Select(f => f.Name).ToList();
        Assert.DoesNotContain("m_Enabled", layout);
        Assert.True(layout.IndexOf("unityVersion") < layout.IndexOf("sdkVersion"));
        var sets = data.Fields.Single(f => f.Name == "faceTrackingBlendshapesSetList");
        Assert.Equal("FaceTrackingBlendshapesSet", sets.Element!.Type);
        Assert.Contains(sets.Element.Members, f => f.Name == "setWeight");
    }

    [Fact]
    public void KeepsCapturedPipelineMetadataButNeverAcceptsTheSceneAsAnUploadDestination()
    {
        var root = new SceneDocument().CreateGameObject("Avatar");
        root.AddSnapshot(Pipeline(F.Scalar("blueprintId", "string", "stale"),
            F.Scalar("assetBundleUnityVersion", "string", "captured"),
            F.Scalar("contentType", "Enum", 0), F.Scalar("fallbackStatus", "Enum", 2),
            F.Scalar("launchedFromSDKPipeline", "bool", false), F.Scalar("completedSDKPipeline", "bool", false)));
        var data = AvatarScriptData.Pipeline(Profile, root);
        Assert.Equal("", data.Values["blueprintId"].Value);
        Assert.Equal("captured", data.Values["assetBundleUnityVersion"].Value);
        Assert.Equal(2L, data.Values["fallbackStatus"].Value);
        Assert.Equal(6, data.Fields.Length);
    }

    [Fact]
    public void SupportsOlderSeparatePlaybackSettings()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Avatar");
        root.AddSnapshot(Descriptor(F.Scalar("autoFootsteps", "bool", false)));
        root.AddSnapshot(new ObjectSnapshot("AvatarPlayback", "PlayableLayers", [
            F.Scalar("customExpressions", "bool", false), F.Scalar("customizeAnimationLayers", "bool", false),
            F.Reference("controller", "PPtr<RuntimeAnimatorController>", "")]));
        var data = Project(root);
        Assert.False(data.Values["autoFootsteps"].GetValue<bool>());
        Assert.True(data.Values["autoLocomotion"].GetValue<bool>());
        Assert.False(data.Values["customExpressions"].GetValue<bool>());
        Assert.Equal("", data.Values["expressionsMenu"].Value);
        Assert.Equal(1f, data.Values["lipSyncJawClosed"]["w"].Value);
        Assert.DoesNotContain("controller", data.Values.Keys);
        Assert.Empty(data.Values["baseAnimationLayers"].Children);
        using var output = new MemoryStream();
        PrefabBundleWriter.Write(output, scene, "avatar", BundleTarget.StandaloneWindows64, BundleCompression.None, Profile);
        Assert.True(output.Length > 0);
    }

    [Fact]
    public void RejectsAmbiguousOrMalformedPropertiesBeforePublishing()
    {
        var version = F.Scalar("sdkVersion", "string", "one");
        foreach (var snapshot in new[] {
            Descriptor(version, version),
            Descriptor(F.Reference("sdkVersion", "string", "not a string")),
            Descriptor(F.Scalar("futureField", "int", 1)),
            Descriptor(F.Group("faceTrackingMeshes", "vector", [], "string")),
            Descriptor(F.Group("faceTrackingMeshes", "vector", [
                F.Reference("data", "PPtr<$SkinnedMeshRenderer>", "unresolved")], "PPtr<$SkinnedMeshRenderer>")),
            Descriptor(F.Scalar("customizeAnimationLayers", "bool", true)),
            Descriptor(F.Scalar("customExpressions", "bool", true)),
            new ObjectSnapshot("AvatarPlayback", "PlayableLayers", [version]),
            Pipeline(F.Scalar("fallbackStatus", "Enum", 1L << 36)),
            Pipeline(F.Scalar("m_Enabled", "string", "wrong"))
        })
        {
            var scene = new SceneDocument();
            scene.CreateGameObject("Avatar").AddSnapshot(snapshot);
            using var output = new MemoryStream();
            Assert.Throws<InvalidDataException>(() => PrefabBundleWriter.Write(output, scene, "avatar",
                BundleTarget.StandaloneWindows64, BundleCompression.None, Profile));
            Assert.Equal(0, output.Length);
        }
    }
}
