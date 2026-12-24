using System.Numerics;
using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;
using Field = Unilacrum.SnapshotField;

public class CapturedShaderTests
{
    const string Key = "AvatarShader.0";
    static readonly AvatarProfile Profile = new(new("Example.dll", "Example", "Descriptor"),
        new("Example.dll", "Example", "Pipeline"), new Vector3(0, 1.4f, .2f));

    static SceneDocument Sample(Field shader)
    {
        var scene = new SceneDocument();
        var node = scene.AddNode("root", "Sample");
        node.MeshId = scene.AddMesh("triangle", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]).Id;
        scene.AddTexture("pixel", "Shared", 1, 1, [32, 64, 96, 255]);
        node.MaterialId = scene.AddMaterial("paint", Vector3.One, [
            new SceneTextureBinding("pixel", "_MainTex", "", "UV0", Matrix3x2.Identity, embedded: true),
            new SceneTextureBinding("pixel", "_Mask", "", "UV0", Matrix3x2.CreateScale(.5f), embedded: true)
        ]).Id;
        node.AddSnapshot(new ObjectSnapshot("AvatarMaterial.paint", "Material", [shader]));
        return scene;
    }

    static SceneDocument Sample() => Sample(Field.Reference("shader", "Shader", Key));

    [Fact]
    public void KeepsNamedBindingsAndSharesImageStorageOnlyForAvatars()
    {
        using var file = new MemoryStream();
        ScenePackage.Write(file, Sample());
        file.Position = 0;
        var scene = ScenePackage.Read(file);
        var material = scene.Materials["paint"];
        Assert.Equal(new[] { "_MainTex", "_Mask" }, material.Textures.Select(b => b.Property));
        Assert.Equal(.5f, material.Textures[1].MaterialUVTransform.M11);
        var plan = new PrefabPlan(scene, BundleTarget.StandaloneWindows64, allowAvatarRoot: true);
        Assert.Equal("pixel", Assert.Single(plan.Textures).Key);
        Assert.Throws<NotSupportedException>(() => new PrefabPlan(scene, BundleTarget.StandaloneWindows64));
    }

    static void Rejects<T>(SceneDocument scene, BundleTarget target = BundleTarget.StandaloneWindows64)
        where T : Exception
    {
        using var output = new MemoryStream();
        Assert.Throws<T>(() => PrefabBundleWriter.Write(output, scene, "sample", target,
            BundleCompression.Lz4HC, Profile));
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void RejectsInvalidShaderReferencesBeforePublishing()
    {
        Rejects<InvalidDataException>(Sample());
        foreach (var link in new[] {
            Field.Reference("shader", "Texture2D", Key),
            Field.Reference("shader", "Shader", "AvatarShader.1"),
            Field.Scalar("shader", "Shader", Key)
        })
        {
            var scene = Sample(link);
            scene.Roots.Single().AddSnapshot(new ObjectSnapshot(Key, "Shader", []));
            Rejects<InvalidDataException>(scene);
        }
        var wrongType = Sample();
        wrongType.Roots.Single().AddSnapshot(new ObjectSnapshot(Key, "Material", []));
        Rejects<InvalidDataException>(wrongType);
    }

    [Fact]
    public void RequiresWin64AndRejectsConflictingProfiles()
    {
        var scene = Sample();
        Rejects<NotSupportedException>(scene, BundleTarget.StandaloneLinux64);
        scene.Roots.Single().AddSnapshot(new ObjectSnapshot("Unilacrum/AvatarDiffuse", "Shader", []));
        Rejects<InvalidDataException>(scene);
    }
}
