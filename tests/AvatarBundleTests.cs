using System.Numerics;
using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;

public class AvatarBundleTests
{
    static AvatarProfile.Script Script(string type) => new("Assembly-CSharp.dll", "Example", type);

    static AvatarProfile Profile(bool marker = false) => new(Script("Descriptor"), Script("Manager"),
        new Vector3(0, 1.4f, .2f), marker ? Script("LocalMarker") : null);

    [Theory]
    [InlineData(BundleCompression.None)]
    [InlineData(BundleCompression.Lz4)]
    [InlineData(BundleCompression.Lz4HC)]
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
