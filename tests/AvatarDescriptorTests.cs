// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;

public class AvatarDescriptorTests
{
    static readonly AvatarProfile Profile = new(new("Example.dll", "Example", "Descriptor"),
        new("Example.dll", "Example", "Pipeline"), new Vector3(0, 1.4f, .2f));

    [Fact]
    public void WritesCapturedLipSyncWithLocalRendererAndJawReferences()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Avatar");
        var jaw = root.CreateChild("Jaw");
        var face = root.CreateChild("Face");
        face.MeshId = scene.AddMesh("face", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]).Id;
        face.MaterialId = scene.AddMaterial("skin", Vector3.One).Id;
        var bounds = new SceneBounds(Vector3.Zero, Vector3.One);
        face.SetDeformation([], [], [], renderer: new SceneSkinnedRenderer(bounds, bounds, true), rootBoneId: null);
        root.AddSnapshot(new ObjectSnapshot("AvatarDescriptor", "Descriptor", [
            SnapshotField.Scalar("lipSync", "Enum", 3L),
            SnapshotField.Reference("VisemeSkinnedMesh", "PPtr<$SkinnedMeshRenderer>", face.Id),
            SnapshotField.Group("VisemeBlendShapes", "vector", [SnapshotField.Scalar("data", "string", "aa")], "string"),
            SnapshotField.Scalar("MouthOpenBlendShapeName", "string", "open"),
            SnapshotField.Reference("lipSyncJawBone", "PPtr<$Transform>", jaw.Id),
            SnapshotField.Group("lipSyncJawOpen", "Quaternion", [
                SnapshotField.Scalar("x", "float", .6f), SnapshotField.Scalar("y", "float", 0f),
                SnapshotField.Scalar("z", "float", 0f), SnapshotField.Scalar("w", "float", .8f)]),
            SnapshotField.Scalar("autoFootsteps", "bool", false),
            SnapshotField.Scalar("autoLocomotion", "bool", false)], "Example", "Example.dll"));

        using var output = new MemoryStream();
        Write(output, scene);
        Assert.True(output.Length > 0);
    }

    [Theory]
    [InlineData("missing", true)]
    [InlineData("transform", true)]
    [InlineData("", false)]
    public void RejectsMalformedVisemeRendererReferencesBeforePublishing(string key, bool pointer)
    {
        const string name = "VisemeSkinnedMesh";
        const string type = "PPtr<$SkinnedMeshRenderer>";
        var scene = new SceneDocument();
        var root = scene.AddNode("transform", "Avatar");
        root.AddSnapshot(new ObjectSnapshot("AvatarDescriptor", "Descriptor", [
            pointer ? SnapshotField.Reference(name, type, key) : SnapshotField.Scalar(name, type, key)]));

        using var output = new MemoryStream();
        Assert.Contains(name, Assert.Throws<InvalidDataException>(() => Write(output, scene)).Message);
        Assert.Equal(0, output.Length);
    }

    static void Write(Stream output, SceneDocument scene) => PrefabBundleWriter.Write(output, scene, "avatar",
        BundleTarget.StandaloneWindows64, BundleCompression.None, Profile);
}
