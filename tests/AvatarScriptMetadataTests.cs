// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;
using Field = Unilacrum.AssetBundle.TypeTree.PlayerField;

public class AvatarScriptMetadataTests
{
    // Observed on self-authored Win64 Humanoid and controller fixtures, SDK 3.11.0-beta.3.
    static void Check(AvatarProfile.Script script, Field[] fields, string id, string hash)
    {
        var tree = TypeTree.CreateScript(script, script.Assembly, fields);
        Assert.Equal(id, Convert.ToHexStringLower(tree.ScriptId));
        Assert.Equal(hash, Convert.ToHexStringLower(tree.TypeHash));
    }

    [Theory]
    [InlineData("VRCCore-Editor.dll", "VRC.Core", "PipelineManager",
        "223e24e4337e1158e0d042d7848d4b12", "3607af82c896f922ab108a0c63b749dd")]
    [InlineData("VRCSDK3A.dll", "VRC.SDK3.Avatars.Components", "VRCAvatarDescriptor",
        "91784a14121bf7d0e7999b7776b4a379", "e1e512adecbc0a9d42c380cb7c705f0e")]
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
        Check(new(assembly, ns, name), fields, id, hash);
    }

    [Theory]
    [InlineData("VRC.SDK3.Dynamics.Constraint.dll", "VRC.SDK3.Dynamics.Constraint.Components", "VRCAimConstraint",
        "5b3910720806b96d4861811deec195d9", "d2d7150d53a39e5878a782714f89e1a6")]
    [InlineData("VRC.SDK3.Dynamics.Constraint.dll", "VRC.SDK3.Dynamics.Constraint.Components", "VRCLookAtConstraint",
        "625f75fd76298fce7fe57413d7eab5df", "380a0fc9041295fb480e60ee1c0c6cf3")]
    [InlineData("VRC.SDK3.Dynamics.Constraint.dll", "VRC.SDK3.Dynamics.Constraint.Components", "VRCParentConstraint",
        "9af329077c002262727201c4c070f641", "1a7a8639d2a2e2d2bf2cd86f550e6587")]
    [InlineData("VRC.SDK3.Dynamics.Constraint.dll", "VRC.SDK3.Dynamics.Constraint.Components", "VRCPositionConstraint",
        "64015f7ce84a66f694f7428f78bebcac", "9efa88c61f9e42fbdd2242ec87b2521b")]
    [InlineData("VRC.SDK3.Dynamics.Constraint.dll", "VRC.SDK3.Dynamics.Constraint.Components", "VRCRotationConstraint",
        "6bfcea08aebf9744e2876b9aa07f67f5", "c863e86a36c0a988635ec1e4deab8e2a")]
    [InlineData("VRC.SDK3.Dynamics.Constraint.dll", "VRC.SDK3.Dynamics.Constraint.Components", "VRCScaleConstraint",
        "478fe6d5b93e80219d6065d92e323c76", "408e5aeee4c27204b10628878ee65ebb")]
    [InlineData("VRC.SDK3.Dynamics.Contact.dll", "VRC.SDK3.Dynamics.Contact.Components", "VRCContactReceiver",
        "aa4fdd44c0d92e1ac71f32b9a46e57db", "c455849708708837f65f3b817d97af26")]
    [InlineData("VRC.SDK3.Dynamics.Contact.dll", "VRC.SDK3.Dynamics.Contact.Components", "VRCContactSender",
        "ff94aca9b4bf989ada4fac9ab00ceb96", "7ac05d05d2ddf06923b3520219cc047a")]
    [InlineData("VRC.SDK3.Dynamics.PhysBone.dll", "VRC.SDK3.Dynamics.PhysBone.Components", "VRCPhysBone",
        "dc9e979997178d0db96e9c70f19423e7", "abf931167cd84b27ad20602e30013027")]
    [InlineData("VRC.SDK3.Dynamics.PhysBone.dll", "VRC.SDK3.Dynamics.PhysBone.Components", "VRCPhysBoneCollider",
        "1d91c25ba1f5f9ad910556fc195ee68a", "1e626378d569737455aaa60d509caead")]
    [InlineData("VRCSDK3A.dll", "VRC.SDK3.Avatars.Components", "VRCHeadChop",
        "7cc9d7eb9bae5e9175782c61bee49ce5", "f8a637fb9353d99503e1962e90fa5fa6")]
    [InlineData("VRCSDK3A.dll", "VRC.SDK3.Avatars.Components", "VRCSpatialAudioSource",
        "b3a1fde90c7193ade04e763bd2a3e44b", "55c549215924539a77e58e416f84dd64")]
    [InlineData("VRCSDK3A.dll", "VRC.SDK3.Avatars.Components", "VRCStation",
        "ffcd5c151d471bc9f8584545eeac8049", "107912ffd338c7fdd317a5427e18cc82")]
    public void MatchesPlayerMetadataForComponents(string assembly, string ns, string name, string id, string hash)
    {
        SnapshotField[] fields = name == "VRCPhysBone" ? [SnapshotField.Scalar("foldout_transforms", "bool", false)] : [];
        var layout = ComponentLayout.For(new ObjectSnapshot("AvatarComponent.0", name, fields, ns, assembly));
        Check(layout.Identity, layout.Fields, id, hash);
    }

    [Theory]
    [InlineData("VRCAnimatorLayerControl", "30ca54ba0f3729fe6e7cad355644a42f", "33446045e65f747020e7a361847dfd27")]
    [InlineData("VRCAnimatorLocomotionControl", "14ceece650c980540d76ed16e96f7134", "989b96eb1ed0b1e4da517bc8e942b5d1")]
    [InlineData("VRCAnimatorTemporaryPoseSpace", "93fe5dd22b4de254d8419bee25941947", "43646ad5511b01907363ce33c22037a2")]
    [InlineData("VRCAnimatorPlayAudio", "6c7d433786ba8b38b2871c215f92901d", "02cceddd2dd5f33d58978b3137e4b17c")]
    [InlineData("VRCAnimatorTrackingControl", "beb3f861d298f92f960c26bac7cd0286", "91287618f5688423221f70f9c5d9f99b")]
    [InlineData("VRCAvatarParameterDriver", "a02062468d7ab73732d32193bebeb9d7", "917641b8d848f252434a8f6c71e88004")]
    [InlineData("VRCPlayableLayerControl", "106150bc557164afcb9ef7c23f128b57", "6b9b54da1fbf2120393aac8b23c9128c")]
    [InlineData("VRCExpressionParameters", "d768bd5367d84c1115193b1ed0adb6ac", "e1ae503cedf453693705022318b3e941")]
    [InlineData("VRCExpressionsMenu", "d5eff0a34be66deb12f53d62d5de7f0f", "ffafb2fc965d8640f3a4366bf3ea128a")]
    public void MatchesPlayerMetadataForPlaybackScripts(string name, string id, string hash)
    {
        bool expression = name.StartsWith("VRCExpression", StringComparison.Ordinal);
        var snapshot = new ObjectSnapshot(expression ? "AvatarExpressions.0" : "AvatarBehaviour.0", name, [],
            expression ? "VRC.SDK3.Avatars.ScriptableObjects" : "VRC.SDK3.Avatars.Components", "VRCSDK3A.dll");
        var layout = ComponentLayout.PlaybackScript(snapshot);
        Check(layout.Identity, layout.Fields, id, hash);
    }

    [Fact]
    public void LegacyPhysBoneUsesItsOwnLayoutWithTheSameIdentity()
    {
        var legacy = ComponentLayout.For(new ObjectSnapshot("AvatarComponent.0", "VRCPhysBone", [],
            "VRC.SDK3.Dynamics.PhysBone.Components", "VRC.SDK3.Dynamics.PhysBone.dll"));
        var tree = TypeTree.CreateScript(legacy.Identity, legacy.Identity.Assembly, legacy.Fields);
        Assert.Equal("dc9e979997178d0db96e9c70f19423e7", Convert.ToHexStringLower(tree.ScriptId));
        Assert.NotEqual("abf931167cd84b27ad20602e30013027", Convert.ToHexStringLower(tree.TypeHash));
        Assert.NotEqual(TypeTree.Create(114, legacy).TypeHash, tree.TypeHash);
    }
}
