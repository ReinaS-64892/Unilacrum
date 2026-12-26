using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;

public class AvatarScriptMetadataTests
{
    const BundleTarget Windows = BundleTarget.StandaloneWindows64;
    const string Sdk = "3.11.0-beta.3";

    [Theory]
    [InlineData("VRCSDK3A.dll", "VRC.SDK3.Avatars.Components", "VRCAvatarDescriptor",
        "91784a14121bf7d0e7999b7776b4a379", "e1e512adecbc0a9d42c380cb7c705f0e")]
    [InlineData("VRCCore-Editor.dll", "VRC.Core", "PipelineManager",
        "223e24e4337e1158e0d042d7848d4b12", "3607af82c896f922ab108a0c63b749dd")]
    [InlineData("VRCSDKBase.dll", "VRC.SDK3", "VRCTestMarker",
        "869ab16330b7ad37b7d619e485943437", "23c38dbd848b9cf3af3568bb5878a195")]
    public void MatchesPlayerMetadataForRootScripts(string assembly, string ns, string name, string id, string hash)
    {
        var fields = name switch
        {
            "VRCAvatarDescriptor" => ComponentLayout.DescriptorFields().ToArray(),
            "PipelineManager" => ComponentLayout.PipelineFields().ToArray(),
            _ => null
        };
        var tree = TypeTree.Create(114, rootFields: fields);
        var result = AvatarScriptMetadata.Resolve(new(assembly, ns, name), assembly, tree, Windows, PrefabPlan.Version, Sdk);
        Assert.Equal(id, Convert.ToHexStringLower(result.ScriptId));
        Assert.Equal(hash, Convert.ToHexStringLower(result.TypeHash));
    }

    [Theory]
    [InlineData("VRCAnimatorLayerControl")]
    [InlineData("VRCAnimatorLocomotionControl")]
    [InlineData("VRCAnimatorTemporaryPoseSpace")]
    [InlineData("VRCAnimatorTrackingControl")]
    [InlineData("VRCAvatarParameterDriver")]
    [InlineData("VRCPlayableLayerControl")]
    [InlineData("VRCExpressionParameters", true)]
    [InlineData("VRCExpressionsMenu", true)]
    public void RecognizesPlaybackLayouts(string name, bool expression = false)
    {
        var snapshot = new ObjectSnapshot(expression ? "AvatarExpressions.0" : "AvatarBehaviour.0", name, [],
            expression ? "VRC.SDK3.Avatars.ScriptableObjects" : "VRC.SDK3.Avatars.Components", "VRCSDK3A.dll");
        var layout = ComponentLayout.PlaybackScript(snapshot);
        var tree = TypeTree.Create(114, layout);
        var result = AvatarScriptMetadata.Resolve(layout.Identity, snapshot.AssemblyName, tree, Windows, PrefabPlan.Version, Sdk);
        Assert.NotEqual(layout.Identity.Identifier, result.ScriptId);
        Assert.NotEqual(tree.StructureHash, result.TypeHash);
    }

    [Fact]
    public void OnlyCurrentPhysBoneLayoutUsesObservedHashes()
    {
        var current = ComponentLayout.For(Bone(SnapshotField.Scalar("foldout_transforms", "bool", false)));
        var legacy = ComponentLayout.For(Bone());
        var script = current.Identity;
        AvatarScriptMetadata Resolve(TypeTree tree) =>
            AvatarScriptMetadata.Resolve(script, script.Assembly, tree, Windows, PrefabPlan.Version, Sdk);

        var currentTree = TypeTree.Create(114, current);
        var legacyTree = TypeTree.Create(114, legacy);
        Assert.NotEqual(currentTree.StructureHash, Resolve(currentTree).TypeHash);
        Assert.Equal(legacyTree.StructureHash, Resolve(legacyTree).TypeHash);

        static ObjectSnapshot Bone(params SnapshotField[] fields) => new("AvatarComponent.0", "VRCPhysBone",
            fields, "VRC.SDK3.Dynamics.PhysBone.Components", "VRC.SDK3.Dynamics.PhysBone.dll");
    }

    [Fact]
    public void RequiresMatchingBuildIdentityAndLayout()
    {
        var script = new AvatarProfile.Script("VRCCore-Editor.dll", "VRC.Core", "PipelineManager");
        var tree = TypeTree.Create(114, rootFields: ComponentLayout.PipelineFields().ToArray());
        void Check(AvatarProfile.Script identity, TypeTree layout, string assembly = null,
            BundleTarget target = Windows, string unity = PrefabPlan.Version, string sdk = Sdk)
        {
            var result = AvatarScriptMetadata.Resolve(identity, assembly ?? identity.Assembly, layout, target, unity, sdk);
            Assert.Equal(identity.Identifier, result.ScriptId);
            Assert.Equal(layout.StructureHash, result.TypeHash);
        }

        Check(script, TypeTree.Create(114));
        Check(new(script.Assembly, "Other", script.Name), tree);
        Check(new("Other.dll", script.Namespace, script.Name), tree);
        Check(script, tree, assembly: script.AssemblyName);
        Check(script, tree, target: BundleTarget.StandaloneLinux64);
        Check(script, tree, unity: "6000.0.68f1");
        Check(script, tree, sdk: "3.11.0");
    }
}
