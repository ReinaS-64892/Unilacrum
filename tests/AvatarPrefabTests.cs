// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using Unilacrum;
using Unilacrum.AssetBundle;
using Unilacrum.Prefabs;
using Unilacrum.Yaml;
using Xunit;
using static Unilacrum.ComponentValue;

public sealed partial class AvatarPrefabTests : IDisposable, IModelImportBackend
{
    readonly string assets = Directory.CreateTempSubdirectory().FullName;
    int modelImports;
    SceneAnimation modelAnimation;
    public void Dispose() => Directory.Delete(assets, true);
    public string Name => "fixture";
    public IReadOnlyCollection<string> Extensions => [".fbx"];

    public SceneDocument Import(string file)
    {
        modelImports++;
        var model = new SceneDocument();
        var node = model.AddNode("source", "Triangle");
        var face = model.AddNode("joint", "Face", node.Id);
        face.LocalPosition = Vector3.UnitY;
        node.HumanoidAvatar = new SceneHumanoidAvatar("Imported", [new SceneHumanBone("Face", "Head")],
            [new SceneSkeletonBone(node.Name, Vector3.Zero, Quaternion.Identity, Vector3.One),
             new SceneSkeletonBone(face.Name, Vector3.UnitY * 2, Quaternion.Identity, Vector3.One, node.Name)]);
        model.AddMesh("mesh", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2],
            null, null, null, null, null, null, null, true, false, "Triangle");
        model.AddMaterial("white", Vector3.One);
        node.MeshId = "mesh";
        node.MaterialId = "white";
        var bounds = new SceneBounds(Vector3.Zero, Vector3.One);
        node.SetDeformation([new SceneBone(node.Id, Matrix4x4.Identity)],
            Enumerable.Range(0, 3).Select(i => new SceneInfluence(i, 0, 1)),
            [new SceneBlendFrame("Smile", 50, new Vector3[3]), new SceneBlendFrame("Smile", 100, new Vector3[3])],
            node.Id, new SceneSkinnedRenderer(bounds, bounds, true));
        if (modelAnimation != null) model.AddAnimation(modelAnimation);
        return model;
    }

    string Fixture(long bone, bool animator = false, Action<SceneNode, SceneNode> configure = null, long? meshId = null)
    {
        const string model = "12345678901234567890123456789012";
        const string mat = "abcdef0123456789abcdef0123456789";
        File.WriteAllText(Path.Combine(assets, "a.fbx"), "");
        File.WriteAllText(Path.Combine(assets, "a.fbx.meta"), "guid: " + model);
        File.WriteAllText(Path.Combine(assets, "a.mat.meta"), "guid: " + mat);
        File.WriteAllText(Path.Combine(assets, "a.mat"), """
            --- !u!21 &2100000
            Material:
              m_SavedProperties:
                m_Colors:
                - _Color: {r: 1, g: 0.5, b: 0, a: 1}
                m_TexEnvs: []
            """);
        var source = new SceneDocument();
        var root = source.AddNode("unity:1:2", "Test");
        var child = source.AddNode("unity:3:4", "Face", root.Id);
        if (animator)
        {
            root.AddComponent(95, 7, "Animator", ("m_Enabled", Text("1")), ("m_Avatar", Reference(9000000, model)));
            child.LocalPosition = Vector3.UnitY * 3;
        }
        var point = Mapping(("x", Text("1")), ("y", Text("2")), ("z", Text("3")));
        if (configure == null)
            root.AddComponent(114, 6, "MonoBehaviour", ("m_Script", Reference(11500000, model)),
                ("ViewPosition", point), ("lipSync", Text("3")), ("VisemeSkinnedMesh", Reference(5)),
                ("VisemeBlendShapes", Sequence(Text("Smile"))));
        else configure(root, child);
        child.AddComponent(137, 5, "SkinnedMeshRenderer", ("m_Enabled", Text("0")),
            ("m_Mesh", Reference(meshId ?? ModelIds.Mesh("Triangle"), model)), ("m_Bones", Sequence(Reference(bone))),
            ("m_Materials", Sequence(Reference(2100000, mat), Reference(2100000, mat))),
            ("m_RootBone", Reference(2)), ("m_BlendShapeWeights", Sequence(Text("25"))),
            ("m_AABB", Mapping(("m_Center", point), ("m_Extent", point))),
            ("m_UpdateWhenOffscreen", Text("0")), ("m_SkinnedMotionVectors", Text("1")), ("m_Quality", Text("2")));
        var path = Path.Combine(assets, "Test.prefab");
        File.WriteAllText(path, SceneYaml.Export(source, "Test.prefab").Single().Content!.Source);
        return path;
    }

    [Fact]
    public void AvatarMeshUsesTheModelImportersSavedFileId()
    {
        string path = Fixture(2, animator: true, meshId: -751);
        File.AppendAllText(Path.Combine(assets, "a.fbx.meta"),
            "\nModelImporter:\n  internalIDToNameTable:\n  - {first: {43: -751}, second: Triangle}\n");
        var scene = AvatarPrefab.Import(assets, path, this).Scene;
        Assert.Equal(1, modelImports);
        var face = scene.Nodes.Single(n => n.Name == "Face");
        Assert.EndsWith("--751", face.MeshId);
        Assert.Equal(3, scene.Meshes[face.MeshId].Vertices.Count);
    }

    [Fact]
    public void RootAnimatorAndMeshShareOneModelAndRetainAllPoses()
    {
        var scene = AvatarPrefab.Import(assets, Fixture(2, animator: true), this).Scene;
        Assert.Equal(1, modelImports);
        var rig = Assert.IsType<SceneHumanoidAvatar>(scene.Roots.Single().HumanoidAvatar);
        Assert.Equal(Vector3.UnitY, rig.DefaultPose[1].Position);
        Assert.Equal(Vector3.UnitY * 2, rig.Skeleton[1].Position);
        Assert.Equal(Vector3.UnitY * 3, scene.Nodes.Single(n => n.Name == "Face").LocalPosition);
    }

    [Fact]
    public void ResolvesImageRowsAndMainTextureTransform()
    {
        var path = Fixture(2);
        // Top-origin, one column of two BGR pixels. Red is above blue.
        File.WriteAllBytes(Path.Combine(assets, "t.tga"), [
            0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 2, 0, 24, 32,
            0, 0, 255, 255, 0, 0]);
        File.WriteAllText(Path.Combine(assets, "t.tga.meta"), "guid: 01234567890123456789012345678901");
        File.WriteAllText(Path.Combine(assets, "a.mat"), """
            --- !u!21 &2100000
            Material:
              m_SavedProperties:
                m_Colors: []
                m_TexEnvs:
                - _MainTex:
                    m_Texture: {fileID: 2800000, guid: 01234567890123456789012345678901, type: 3}
                    m_Scale: {x: 2, y: 0.5}
                    m_Offset: {x: 0.25, y: -0.5}
            """);
        var scene = AvatarPrefab.Import(assets, path, this).Scene;
        var texture = Assert.Single(scene.Textures).Value;
        Assert.Equal(new byte[] { 0, 0, 255, 255, 255, 0, 0, 255 }, texture.Rgba32.ToArray());
        var binding = Assert.Single(Assert.Single(scene.Materials).Value.Textures);
        Assert.Equal(texture.Id, binding.Id);
        Assert.Equal(new Matrix3x2(2, 0, 0, .5f, .25f, -.5f), binding.MaterialUVTransform);
    }

    [Fact]
    public void RefusesAmbiguousDependencies()
    {
        var path = Fixture(2);
        File.Copy(Path.Combine(assets, "a.fbx.meta"), Path.Combine(assets, "b.fbx.meta"));
        Assert.Throws<InvalidDataException>(() => AvatarPrefab.Import(assets, path, this));
        Assert.Equal(0, modelImports);
    }

    [Fact]
    public void ProjectsRendererAndDescriptorThroughPackageAndWriter()
    {
        var result = AvatarPrefab.Import(assets, Fixture(2), this);
        using var stream = new MemoryStream();
        ScenePackage.Write(stream, result.Scene);
        stream.Position = 0;
        var scene = ScenePackage.Read(stream);
        var face = scene.Nodes.Single(n => n.Name == "Face");
        Assert.False(face.RendererEnabled);
        Assert.Equal("unity:1:2", Assert.Single(face.Deformation.Bones).NodeId);
        Assert.Equal(SceneSkinQuality.Bone2, face.Deformation.Renderer.Quality);
        Assert.Equal(2, face.Deformation.Frames.Count);
        Assert.All(face.Deformation.Frames, frame => Assert.Equal(25, frame.Weight));
        Assert.Equal(2, face.Snapshots["Renderer.materials"]["m_Materials"].Children.Count);
        Assert.Equal(.5f, Assert.Single(scene.Materials).Value.BaseColor.Y);
        Assert.Equal(face.Id, scene.Roots.Single().Snapshots["AvatarDescriptor"]["VisemeSkinnedMesh"].Value);
        using var output = new MemoryStream();
        PrefabBundleWriter.Write(output, scene, "fixture.prefab.unity3d", BundleTarget.StandaloneWindows64,
            BundleCompression.None, new AvatarProfile(new("Test.dll", "Test", "VRCAvatarDescriptor"),
                new("Test.dll", "Test", "Pipeline"), Vector3.Zero));
        Assert.True(output.Length > 0);
    }

    [Fact]
    public void RejectsUnresolvedBone() =>
        Assert.Throws<InvalidDataException>(() => AvatarPrefab.Import(assets, Fixture(999), this));
}
