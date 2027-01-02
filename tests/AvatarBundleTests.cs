// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;

public class AvatarBundleTests
{
    static AvatarProfile.Script Script(string type) => new("Assembly-CSharp.dll", "Example", type);

    static AvatarProfile Profile(bool marker = false) => new(Script("Descriptor"), Script("Manager"),
        new Vector3(0, 1.4f, .2f), marker ? Script("LocalMarker") : null);

    const string Destination = "avtr_12345678-abcd-4321-8765-abcdef123456";

    [Theory]
    [InlineData(null)]
    [InlineData("Different.Root")]
    public void AvatarHashesUseTheRootAndNestedMachinePath(string rootName)
    {
        var root = UploadRoot();
        static SnapshotField Text(string field, string name) => SnapshotField.Scalar(field, "string", name);
        static SnapshotField Machine(string path) => SnapshotField.Group("data", "Machine", [Text("path", path)]);
        static SnapshotField State(int owner) => SnapshotField.Group("data", "State", [
            SnapshotField.Scalar("machine", "int", owner), Text("name", "Idle")]);
        var layer = SnapshotField.Group("data", "Layer", [
            SnapshotField.Group("machines", "vector", [Machine("Face.A"), Machine("Face.A.Toggle")], "Machine"),
            SnapshotField.Group("states", "vector", [State(0), State(1)], "State")]);
        if (rootName != null)
            layer = SnapshotField.Group("data", "Layer", layer.Children.Append(Text("rootMachineName", rootName)));
        root.AddSnapshot(new ObjectSnapshot("AvatarController.0", "AnimatorController", [
            SnapshotField.Group("layers", "vector", [layer], "Layer")]));
        static SnapshotField Layers(string key) => SnapshotField.Group("baseAnimationLayers", "CustomAnimLayer",
            [SnapshotField.Group("data", "CustomAnimLayer", [
                SnapshotField.Reference("animatorController", "PPtr<$RuntimeAnimatorController>", key)])], "CustomAnimLayer");
        var table = AvatarScriptData.AnimationHashes(root, Layers("AvatarController.0"));
        Assert.Equal(new[] { "Idle", "Toggle.Idle" }, table.Children.Select(e => e["name"].Value));
        Assert.Equal((long)unchecked((int)AnimationWriter.Id((rootName ?? "Face.A") + ".Toggle.Idle")), table.Children[1]["hash"].Value);
        Assert.Empty(AvatarScriptData.AnimationHashes(root, Layers("")).Children);
        Assert.Null(AvatarScriptData.AnimationHashes(root, Layers("AvatarController.99")));
    }

    static SceneNode UploadRoot(string pipelineAssembly = "VRCCore-Editor.dll", string capturedId = null)
    {
        var root = new SceneDocument().CreateGameObject("LocalAvatar");
        root.AddSnapshot(new ObjectSnapshot("AvatarDescriptor", "VRCAvatarDescriptor", [
            SnapshotField.Group("ViewPosition", "Vector3f", [
                SnapshotField.Scalar("x", "float", .1f), SnapshotField.Scalar("y", "float", 1.6f),
                SnapshotField.Scalar("z", "float", -.2f)])
        ], "VRC.SDK3.Avatars.Components", "VRCSDK3A.dll"));
        root.AddSnapshot(new ObjectSnapshot("PipelineManager", "PipelineManager",
            capturedId == null ? [] : [SnapshotField.Scalar("blueprintId", "string", capturedId)],
            "VRC.Core", pipelineAssembly));
        return root;
    }

    [Theory]
    [InlineData(null)] // Older .ulac files omitted this field.
    [InlineData(Destination)]
    public void UploadPipelineUsesTheConfirmedBlueprint(string capturedId)
    {
        var root = UploadRoot(capturedId: capturedId);
        var data = AvatarScriptData.Pipeline(AvatarProfile.ForUpload(root, Destination), root);
        Assert.Equal(Destination, data.Values["blueprintId"].Value);
        Assert.Equal("", data.Values["assetBundleUnityVersion"].Value);
        Assert.Equal(6, data.Fields.Length);
    }

    static SceneNode MinimalRoot(string id, string last = "PipelineManager")
    {
        var root = UploadRoot(capturedId: id);
        root.Name = $"prefab-id-v1_{Destination}_1234567890";
        root.AddSnapshot(new ObjectSnapshot("GameObject.components", "GameObject", [
            SnapshotField.Group("m_Component", "vector", new[] { "Transform", "Animator", "AvatarDescriptor", last }
                .Select(k => SnapshotField.Reference("data", "PPtr<Component>", k)), "PPtr<Component>")
        ]));
        root.AddSnapshot(new ObjectSnapshot("Animator.settings", "Animator", [
            SnapshotField.Scalar("m_Enabled", "bool", true),
            SnapshotField.Scalar("m_CullingMode", "int", 0),
            SnapshotField.Scalar("m_UpdateMode", "int", 0),
            SnapshotField.Scalar("m_ApplyRootMotion", "bool", false),
            SnapshotField.Scalar("m_LinearVelocityBlending", "bool", false),
            SnapshotField.Scalar("m_StabilizeFeet", "bool", false),
            SnapshotField.Scalar("m_AnimatePhysics", "bool", false),
            SnapshotField.Scalar("m_HasTransformHierarchy", "bool", true),
            SnapshotField.Scalar("m_AllowConstantClipSamplingOptimization", "bool", true),
            SnapshotField.Scalar("m_KeepAnimatorStateOnDisable", "bool", false),
            SnapshotField.Scalar("m_WriteDefaultValuesOnDisable", "bool", false)
        ]));
        return root;
    }

    static void WriteMinimal(SceneNode root, bool anonymous = false)
    {
        var profile = anonymous ? AvatarProfile.ForAnonymousCheck(root, Destination) : AvatarProfile.ForUpload(root, Destination);
        using var output = new MemoryStream();
        PrefabBundleWriter.Write(output, root.Scene, root.Name + ".prefab.unity3d", BundleTarget.StandaloneWindows64,
            BundleCompression.Lzma, profile);
        Assert.True(output.Length > 0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CapturedSingleRootCanOmitBothRigAndGeometry(bool anonymous) =>
        WriteMinimal(MinimalRoot(anonymous ? "" : Destination), anonymous);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(true, BundleTarget.Android)]
    [InlineData(false, BundleTarget.iOS)]
    public void PackageProjectedAvatarWithoutChangingSourceName(bool anonymous, BundleTarget target = BundleTarget.StandaloneWindows64)
    {
        var root = MinimalRoot(anonymous ? "" : Destination);
        root.Name = "Source Avatar";
        var profile = anonymous ? AvatarProfile.ForAnonymousCheck(root, Destination) : AvatarProfile.ForUpload(root, Destination);
        using var stream = new MemoryStream();
        AvatarBundleWriter.Write(stream, root.Scene, profile, target);
        Assert.True(stream.Length > 0);
        Assert.Equal("Source Avatar", root.Name);
        Assert.Throws<ArgumentException>(() => AvatarBundleWriter.Write(stream, root.Scene, profile));
    }

    [Fact]
    public void PackageRejectsTestProfilesAndMismatchedBlueprints()
    {
        var root = MinimalRoot("");
        root.Name = "Unassigned";
        using var stream = new MemoryStream();
        Assert.Throws<ArgumentException>(() => AvatarBundleWriter.Write(stream, root.Scene, Profile(true)));
        Assert.Throws<InvalidDataException>(() => AvatarBundleWriter.Write(stream, root.Scene, AvatarProfile.ForUpload(root, Destination)));
        Assert.Equal("Unassigned", root.Name);
    }

    [Fact]
    public void LocalPipelineUsesItsTemporaryIdWithoutSettingAnUploadDestination()
    {
        var root = new SceneDocument().CreateGameObject("Test");
        var local = Profile(true);
        Assert.Equal("", AvatarScriptData.Pipeline(local, root).Values["blueprintId"].Value);
        local.LocalTestId = Destination;
        Assert.Equal(Destination, AvatarScriptData.Pipeline(local, root).Values["blueprintId"].Value);
        Assert.Empty(local.BlueprintId);
        Assert.Empty(local.ContainerId);
        Assert.False(root.Snapshots.ContainsKey("PipelineManager"));
        using var output = new MemoryStream();
        Assert.Throws<ArgumentException>(() => AvatarBundleWriter.Write(output, root.Scene, local, BundleTarget.Android));
        Assert.Throws<NotSupportedException>(() => PrefabBundleWriter.Write(output, root.Scene, "test",
            BundleTarget.iOS, BundleCompression.None, local));
    }

    [Fact]
    public void AnIncompleteAvatarIsNotASingleRootDiagnostic()
    {
        var root = MinimalRoot(Destination);
        root.CreateChild("Unexpected");
        Assert.Throws<InvalidDataException>(() => WriteMinimal(root));
        Assert.Throws<InvalidDataException>(() => WriteMinimal(MinimalRoot(Destination, "Animator")));
        var missing = UploadRoot(capturedId: Destination);
        missing.Name = root.Name;
        Assert.Throws<InvalidDataException>(() => WriteMinimal(missing));
        Assert.Throws<InvalidDataException>(() => WriteMinimal(MinimalRoot("")));
    }

    [Fact]
    public void KeepsAnUnassignedBlueprintEmptyAndUsesTheTemporaryIdOnlyForTheContainer()
    {
        var root = UploadRoot(capturedId: "");
        var check = AvatarProfile.ForAnonymousCheck(root, Destination);
        Assert.Equal(Destination, check.ContainerId);
        Assert.Empty(check.BlueprintId);
        Assert.Null(check.TestMarker);
        Assert.Equal("", AvatarScriptData.Pipeline(check, root).Values["blueprintId"].Value);
        Assert.Throws<InvalidDataException>(() => AvatarScriptData.Pipeline(AvatarProfile.ForUpload(root, Destination), root));
        Assert.Throws<InvalidDataException>(() => AvatarScriptData.Pipeline(check, UploadRoot(capturedId: Destination)));
        Assert.Throws<ArgumentException>(() => AvatarProfile.ForAnonymousCheck(root, ""));
    }

    [Fact]
    public void RejectsAnUploadWhenTheCapturedBlueprintDiffersFromTheDestination()
    {
        var root = UploadRoot(capturedId: "avtr_87654321-abcd-4321-8765-abcdef123456");
        var profile = AvatarProfile.ForUpload(root, Destination);
        var error = Assert.Throws<InvalidDataException>(() => AvatarScriptData.Pipeline(profile, root));
        Assert.Contains("blueprintId", error.Message);
    }

    [Fact]
    public void UploadUsesOnlyTheExplicitDestinationAndExcludesLocalTestMarkers()
    {
        var profile = AvatarProfile.ForUpload(UploadRoot(), Destination);
        Assert.Equal(Destination, profile.BlueprintId);
        Assert.Null(profile.TestMarker);
        Assert.Equal(2, profile.Scripts.Length);
        Assert.Equal(new Vector3(.1f, 1.6f, -.2f), profile.ViewPosition);
        Assert.Empty(Profile(true).BlueprintId);
        Assert.Throws<InvalidDataException>(() => AvatarProfile.ForUpload(UploadRoot("Other.dll"), Destination));
    }

    [Theory]
    [InlineData("")]
    [InlineData("avtr_00000000-0000-0000-0000-000000000000")]
    [InlineData("wrld_12345678-abcd-4321-8765-abcdef123456")]
    [InlineData(Destination + "/extra")]
    [InlineData(Destination + " ")]
    public void UploadRequiresAnAvatarId(string id)
    {
        Assert.Throws<ArgumentException>(() => AvatarProfile.ForUpload(UploadRoot(), id));
    }

    [Theory]
    [InlineData(BundleCompression.None)]
    [InlineData(BundleCompression.Lz4)]
    [InlineData(BundleCompression.Lz4HC)]
    [InlineData(BundleCompression.Lzma)]
    public void WritesAScriptedPrefabWithoutAnEditor(BundleCompression mode)
    {
        var scene = new SceneDocument();
        scene.CreateGameObject("Probe");
        using var output = new MemoryStream();
        PrefabBundleWriter.Write(output, scene, "sample.prefab.unity3d", BundleTarget.StandaloneWindows64, mode, Profile());
        Assert.True(output.Length > 0);
        Assert.True(output.CanWrite);
    }

    [Fact]
    public void RejectsConflictingMonoScriptNamesWithinAnAssembly()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Sample");
        root.AddSnapshot(new ObjectSnapshot("AvatarDescriptor", "Descriptor", [], "Example",
            "Assembly-CSharp.dll", "Assembly-CSharp"));
        root.AddSnapshot(new ObjectSnapshot("PipelineManager", "Manager", [], "Example",
            "Assembly-CSharp.dll", "Assembly-CSharp.dll"));
        using var output = new MemoryStream();
        var error = Assert.Throws<InvalidDataException>(() => PrefabBundleWriter.Write(output, scene,
            "sample", BundleTarget.StandaloneWindows64, BundleCompression.Lzma, Profile()));
        Assert.Contains("Conflicting MonoScript names", error.Message);
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void RequiresAnExplicitProfileAndCapturedGenericRig()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Beacon");
        using var output = new MemoryStream();
        void Write(AvatarProfile profile) => PrefabBundleWriter.Write(output, scene, "avatar",
            BundleTarget.StandaloneWindows64, BundleCompression.Lz4HC, profile);
        Assert.Throws<InvalidDataException>(() => Write(Profile(true)));
        root.GenericAvatar = new SceneGenericAvatar("Rig");
        Assert.Throws<NotSupportedException>(() =>
            PrefabBundleWriter.Write(output, scene, "avatar", BundleTarget.StandaloneWindows64));
        Assert.Contains("Animator.avatar", Assert.Throws<InvalidDataException>(() => Write(Profile())).Message);
        root.AddSnapshot(new ObjectSnapshot("Animator.avatar", "WrongType", []));
        Assert.Throws<InvalidDataException>(() => Write(Profile()));
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void HumanoidNeedsItsOwnMatchingBuiltAvatar()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Humanoid");
        var child = root.CreateChild("Hips");
        var rig = new SceneHumanoidAvatar("Rig", [new SceneHumanBone("Hips", "Hips")],
            [new SceneSkeletonBone("Hips", Vector3.Zero, Quaternion.Identity, Vector3.One)]);
        using var output = new MemoryStream();
        void Write() => PrefabBundleWriter.Write(output, scene, "human", BundleTarget.StandaloneWindows64,
            BundleCompression.Lz4HC, Profile(true));
        child.HumanoidAvatar = rig;
        Assert.Contains("Animator.avatar", Assert.Throws<InvalidDataException>(Write).Message);
        child.HumanoidAvatar = null;
        root.HumanoidAvatar = rig;
        Assert.Throws<NotSupportedException>(() => new PrefabPlan(scene, BundleTarget.StandaloneWindows64));
        Assert.Contains("Animator.avatar", Assert.Throws<InvalidDataException>(Write).Message);
        root.AddSnapshot(new ObjectSnapshot("Animator.avatar", "Avatar", [
            SnapshotField.Group("m_HumanDescription", "HumanDescription", [
                SnapshotField.Group("m_Human", "vector", [], "HumanBone")])]));
        Assert.Contains("does not match", Assert.Throws<InvalidDataException>(Write).Message);
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void ParallelLocalRecordsAndStreamedMipChainsMatchSerialOutput()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Preview");
        var pixels = new byte[(256 * 256 + 128 * 128) * 4];
        new Random(100).NextBytes(pixels);
        scene.AddTexture("tex", "Color", 256, 256, pixels, mipCount: 2);
        scene.AddMaterial("paint", Vector3.One, [
            new SceneTextureBinding("tex", "DiffuseColor", "", "UV0", Matrix3x2.Identity, embedded: true)]);
        for (int i = 0; i < 8; i++)
        {
            var child = root.CreateChild("Mesh" + i);
            child.MeshId = scene.AddMesh("mesh" + i, [Vector3.Zero, Vector3.UnitX, Vector3.UnitY * (i+1)], [0,1,2],
                normals: [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ], uv0: [Vector2.Zero, Vector2.UnitX, Vector2.UnitY]).Id;
            child.MaterialId = "paint";
        }
        root.AddSnapshot(new ObjectSnapshot("Unilacrum/AvatarDiffuse", "Shader", [
            SnapshotField.Scalar("Vertex", "D3D11", new byte[] { 1 }),
            SnapshotField.Scalar("Fragment", "D3D11", new byte[] { 2 })]));
        byte[] Write(int workers)
        {
            using var output = new MemoryStream();
            PrefabBundleWriter.WriteCore(output, scene, "preview", BundleTarget.StandaloneWindows64,
                BundleCompression.None, Profile(true), workers);
            return output.ToArray();
        }
        Assert.Equal(Write(1), Write(4));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShapeRecordsMergeIndependentDeltaChannelsInVertexOrder(bool dense)
    {
        var scene = new SceneDocument();
        var node = scene.CreateGameObject("Face");
        var positions = new Vector3[128];
        var normals = new Vector3[128];
        var tangents = new Vector3[128];
        if (dense) Array.Fill(positions, Vector3.UnitX);
        positions[0] = Vector3.UnitZ;
        normals[15] = new Vector3(0, float.Epsilon, 0);
        tangents[15] = Vector3.UnitY;
        tangents[127] = Vector3.UnitX;
        node.SetDeformation([], [], [new("Face", 100, positions, normals, tangents)]);
        using var actual = new MemoryStream();
        using var writer = new BinaryWriter(actual);
        PrefabBundleWriter.WriteShapes(writer, node.Deformation!, null);
        using var expected = new MemoryStream();
        using var reference = new BinaryWriter(expected);
        reference.Write(dense ? 128 : 3);
        for (int i = 0; i < positions.Length; i++)
        {
            if (positions[i] == default && normals[i] == default && tangents[i] == default) continue;
            foreach (var v in new[] { positions[i], normals[i], tangents[i] })
            {
                reference.Write(v.X); reference.Write(v.Y); reference.Write(v.Z);
            }
            reference.Write(i);
        }
        Assert.Equal(expected.ToArray(), actual.ToArray()[..(int)expected.Length]);
    }

    [Fact]
    public void LocalPreviewCanOmitRigWithEmbeddedShader()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Preview");
        root.MeshId = scene.AddMesh("face", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]).Id;
        root.MaterialId = scene.AddMaterial("tint", Vector3.One).Id;
        using var output = new MemoryStream();
        void Write() => PrefabBundleWriter.Write(output, scene, "preview", BundleTarget.StandaloneWindows64,
            BundleCompression.None, Profile(true));
        Assert.Contains("embedded shader", Assert.Throws<InvalidDataException>(Write).Message);
        Assert.Equal(0, output.Length);
        root.AddSnapshot(new ObjectSnapshot("Unilacrum/AvatarDiffuse", "Shader", [
            SnapshotField.Scalar("Vertex", "D3D11", new byte[] { 1 }),
            SnapshotField.Scalar("Fragment", "D3D11", new byte[] { 2 })]));
        Write();
        Assert.True(output.Length > 0);
    }

    [Fact]
    public void RejectsAnIncompleteOrWrongPlatformShaderBeforePublishing()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Beacon");
        root.MeshId = scene.AddMesh("face", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]).Id;
        root.MaterialId = scene.AddMaterial("tint", Vector3.One).Id;
        root.AddSnapshot(new ObjectSnapshot("Unilacrum/Beacon", "Shader", []));
        using var output = new MemoryStream();
        void Write(BundleTarget target) => PrefabBundleWriter.Write(output, scene, "beacon", target,
            BundleCompression.Lz4HC, Profile());
        Assert.Throws<NotSupportedException>(() => Write(BundleTarget.StandaloneLinux64));
        Assert.Contains("Vertex", Assert.Throws<InvalidDataException>(() => Write(BundleTarget.StandaloneWindows64)).Message);
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void RejectsInvalidScriptNamesViewpointsAndPaths()
    {
        Assert.Throws<ArgumentException>(() => new AvatarProfile.Script("path/other.dll", "Example", "Sample"));
        Assert.Throws<ArgumentException>(() => new AvatarProfile.Script(".dll", "Example", "Sample"));
        Assert.Throws<ArgumentException>(() => Script("Name\0suffix"));
        Assert.Throws<InvalidDataException>(() =>
            new AvatarProfile(Script("Descriptor"), Script("Manager"), new Vector3(float.NaN)));
        var scene = new SceneDocument();
        scene.CreateGameObject("Root");
        using var output = new MemoryStream();
        Assert.Throws<ArgumentException>(() =>
            PrefabBundleWriter.Write(output, scene, "x.prefab.unity3d", BundleTarget.StandaloneWindows64));
        Assert.Throws<ArgumentException>(() =>
            PrefabBundleWriter.Write(output, scene, "../x.prefab.unity3d", BundleTarget.StandaloneWindows64,
                BundleCompression.Lz4HC, Profile()));
        Assert.Equal(0, output.Length);
    }
}
