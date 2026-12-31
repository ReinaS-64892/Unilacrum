// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;
using static Unilacrum.ComponentValue;

public class AvatarMaterialTests
{
    const string MaterialType = "PPtr<Material>";
    static readonly AvatarProfile Profile = new(new("Example.dll", "Example", "Descriptor"),
        new("Example.dll", "Example", "Manager"), Vector3.Zero);

    [Fact]
    public void DefaultParticlesUseTransparentBlendingAndPlayerTexture()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Particles");
        var importer = new Unilacrum.Prefabs.ShaderLabCompiler(scene, "", _ => throw new InvalidOperationException(),
            _ => throw new InvalidOperationException(), (_, _) => { });
        var material = Unilacrum.Prefabs.ShaderLabCompiler.DefaultParticleMaterial();
        Assert.True(importer.TryStandardParticles("default", material));
        var snapshot = root.Snapshots["AvatarMaterial.default"];
        Assert.Equal(3000, snapshot["queue"].GetValue<long>());
        var slot = Assert.Single(snapshot["textureSlots"].Children);
        Assert.Equal("_MainTex", slot["property"].GetValue<string>());
        Assert.Equal(10307, slot["builtinTextureId"].GetValue<long>());
        var floats = snapshot["m_Floats"].Children.ToDictionary(f => f["first"].GetValue<string>(), f => f["second"].GetValue<float>());
        Assert.Equal(5f, floats["_SrcBlend"]);
        Assert.Equal(10f, floats["_DstBlend"]);
        Assert.Equal(0f, floats["_ZWrite"]);
    }

    [Theory]
    [InlineData(10300)]
    [InlineData(10307)]
    public void ParticleTextureKeepsBuiltinExtraPointerAndScale(int textureId)
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Particles");
        var plan = new PrefabPlan(scene, BundleTarget.StandaloneWindows64, true);
        var importer = new Unilacrum.Prefabs.ShaderLabCompiler(scene, "", _ => throw new InvalidOperationException(),
            _ => throw new InvalidOperationException(), (_, _) => { });
        var slot = Mapping(("m_Texture", Reference(textureId, "0000000000000000f000000000000000", 0)),
            ("m_Scale", Mapping(("x", Text("2")), ("y", Text("1")))),
            ("m_Offset", Mapping(("x", Text("0")), ("y", Text("0")))));
        var saved = Mapping(("m_TexEnvs", Sequence(Mapping(("_MainTex", slot)))));
        Assert.True(importer.TryStandardParticles("dust", Mapping(("m_Name", Text("Dust")), ("m_SavedProperties", saved))));
        var slots = root.Snapshots["AvatarMaterial.dust"]["textureSlots"];
        using var stream = new MemoryStream();
        using var writer = new PrefabBundleWriter.RecordWriter(stream, true);
        PrefabBundleWriter.MaterialTextures(writer, scene.Materials["dust"], plan, null, slots, false);
        Assert.True(writer.UsesBuiltinTextures);
        var bytes = stream.ToArray();
        Assert.Equal(1, BitConverter.ToInt32(bytes, 0));
        Assert.Equal(1, BitConverter.ToInt32(bytes, 16));
        Assert.Equal((long)textureId, BitConverter.ToInt64(bytes, 20));
        Assert.Equal(2f, BitConverter.ToSingle(bytes, 28));
    }

    [Fact]
    public void PreloadsEachDefaultMeshOnceWithoutAllocatingLocalMeshRecords()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Primitives");
        scene.AddMaterial("paint", Vector3.One);
        foreach (var (name, path) in new[] { ("quad", 10210L), ("cube", 10202L), ("alsoCube", 10202L) })
        {
            var child = root.CreateChild(name);
            child.MeshId = scene.AddMesh(name, [], []).Id;
            child.MaterialId = "paint";
            child.MeshCollider = true;
            root.AddSnapshot(new ObjectSnapshot("AvatarMesh." + name, "Mesh",
                [SnapshotField.Scalar("defaultResourceId", "long", path)]));
        }
        var plan = new PrefabPlan(scene, BundleTarget.StandaloneWindows64, true);
        Assert.Empty(plan.Meshes);
        Assert.Equal([10202L, 10210L], plan.DefaultMeshIds);
        Assert.Equal(2, plan.BuiltinExtraFile);
        foreach (var child in scene.Nodes.Where(n => n.MeshId != ""))
        {
            var filter = plan.Nodes[child.Id].FilterReference;
            Assert.Equal(1, filter.File);
            Assert.Equal(child.MeshId == "quad" ? 10210 : 10202, filter.Path);
        }
        using var output = new MemoryStream();
        PrefabBundleWriter.Write(output, scene, "avatar", plan.Target, BundleCompression.None, Profile);
        Assert.True(output.Length > 0);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(10205, false)]
    [InlineData(10202, true)]
    public void RejectsUnknownOrConflictingDefaultMeshReferences(long path, bool hasGeometry)
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Sample");
        root.MeshId = hasGeometry
            ? scene.AddMesh("mesh", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]).Id
            : scene.AddMesh("mesh", [], []).Id;
        root.MaterialId = scene.AddMaterial("paint", Vector3.One).Id;
        root.AddSnapshot(new ObjectSnapshot("AvatarMesh.mesh", "Mesh",
            [SnapshotField.Scalar("defaultResourceId", "long", path)]));
        Assert.Throws<InvalidDataException>(() => new PrefabPlan(scene, BundleTarget.StandaloneWindows64, true));
    }

    [Fact]
    public void UsesTextureMetadataOnlyForAvatarExports()
    {
        long Write(bool avatar, params SnapshotField[] fields)
        {
            var scene = new SceneDocument();
            var node = scene.CreateGameObject("Sample");
            node.MeshId = scene.AddMesh("mesh", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2],
                normals: [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ], uv0: [Vector2.Zero, Vector2.UnitX, Vector2.UnitY]).Id;
            scene.AddTexture("image", "Texture", 2, 2, new byte[20], mipCount: 2);
            node.MaterialId = scene.AddMaterial("paint", Vector3.One, [
                new SceneTextureBinding("image", "DiffuseColor", "", "UV0", Matrix3x2.Identity, embedded: true)
            ]).Id;
            if (fields.Length != 0)
                node.AddSnapshot(new ObjectSnapshot("AvatarTexture.image", "Texture2D", fields));
            using var output = new MemoryStream();
            PrefabBundleWriter.Write(output, scene, "avatar", BundleTarget.StandaloneWindows64,
                BundleCompression.None, avatar ? Profile : null);
            return output.Length;
        }
        var group = SnapshotField.Scalar("m_MipmapLimitGroupName", "string", "Character");
        Assert.True(Write(true, group, SnapshotField.Scalar("m_IsReadable", "bool", false),
            SnapshotField.Scalar("m_StreamingMipmaps", "bool", true)) > Write(true));
        Assert.Equal(Write(false), Write(false, group));
        Assert.Throws<InvalidDataException>(() => Write(true, SnapshotField.Scalar("m_WrapW", "int", 4)));
    }

    [Fact]
    public void PreservesSparseSkinWeightsAndAnAnchorWithoutBones()
    {
        long Write(bool captured, float last = 0, string anchor = "anchor")
        {
            var scene = Sample(SnapshotField.Reference("data", MaterialType, "base"));
            var node = scene.Roots.Single();
            scene.AddNode("anchor", "Anchor", node.Id);
            node.SetDeformation([], [], Enumerable.Range(0, 8).Select(i =>
                new SceneBlendFrame("shape" + i, 100, new Vector3[3], weight: i == 7 ? last : 0)));
            if (captured)
                node.AddSnapshot(new ObjectSnapshot("SkinnedMeshRenderer.settings", "SkinnedMeshRenderer", [
                    SnapshotField.Group("m_BlendShapeWeights", "vector", [], "float"),
                    SnapshotField.Reference("m_RootBone", "PPtr<Transform>", anchor),
                    SnapshotField.Scalar("m_DirtyAABB", "bool", true)]));
            using var output = new MemoryStream();
            PrefabBundleWriter.Write(output, scene, "avatar", BundleTarget.StandaloneWindows64,
                BundleCompression.None, Profile);
            return output.Length;
        }
        var legacy = Write(false);
        Assert.Equal(legacy - 32, Write(true));
        Assert.Equal(legacy, Write(true, 25));
        Assert.Throws<InvalidDataException>(() => Write(true, anchor: "missing"));
    }

    [Fact]
    public void AllowsTheEmptyMinMaxAabbOnlyForUnweightedBones()
    {
        var emptyMin = new Vector3(float.PositiveInfinity);
        var emptyMax = new Vector3(float.NegativeInfinity);
        void Write(Vector3 min, Vector3 max, bool weighted = false, bool capture = true)
        {
            var scene = new SceneDocument();
            var root = scene.CreateGameObject("Rig");
            var child = root.CreateChild("Mesh");
            child.MeshId = scene.AddMesh("skin", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]).Id;
            child.MaterialId = scene.AddMaterial("white", Vector3.One).Id;
            child.SetDeformation([new SceneBone(root.Id, Matrix4x4.Identity), new SceneBone(child.Id, Matrix4x4.Identity)],
                Enumerable.Range(0, 3).Select(i => new SceneInfluence(i, weighted && i == 2 ? 1 : 0, 1)), [], root.Id);
            SnapshotField Point(string name, Vector3 v) => SnapshotField.Group(name, "Vector3", [
                SnapshotField.Scalar("x", "float", v.X), SnapshotField.Scalar("y", "float", v.Y),
                SnapshotField.Scalar("z", "float", v.Z)]);
            SnapshotField Box(Vector3 a, Vector3 b) => SnapshotField.Group("data", "MinMaxAABB",
                [Point("m_Min", a), Point("m_Max", b)]);
            if (capture)
                root.AddSnapshot(new ObjectSnapshot("AvatarMesh.skin", "Mesh",
                    [SnapshotField.Group("m_BonesAABB", "vector", [Box(Vector3.Zero, Vector3.One), Box(min, max)], "MinMaxAABB")]));
            using var output = new MemoryStream();
            PrefabBundleWriter.Write(output, scene, "skin", BundleTarget.StandaloneWindows64,
                BundleCompression.None, Profile);
        }
        Write(emptyMin, emptyMax);
        Write(default, default, capture: false);
        Write(Vector3.Zero, Vector3.One, weighted: true);
        var error = Assert.Throws<InvalidDataException>(() => Write(emptyMin, emptyMax, weighted: true));
        Assert.Contains("Mesh.m_BonesAABB[1].m_Min.x", error.Message);
        Assert.Throws<InvalidDataException>(() => Write(emptyMax, emptyMin));
        Assert.Throws<InvalidDataException>(() => Write(emptyMin, Vector3.Zero));
        Assert.Throws<InvalidDataException>(() => Write(Vector3.Zero, emptyMax));
        Assert.Throws<InvalidDataException>(() => Write(new(float.PositiveInfinity, 0, 0), emptyMax));
        error = Assert.Throws<InvalidDataException>(() => Write(Vector3.Zero, new(0, 0, float.NaN)));
        Assert.Contains("Mesh.m_BonesAABB[1].m_Max.z", error.Message);
    }

    [Fact]
    public void PreservesCompactBoneChannelsWhenTheInfluencesStillFit()
    {
        long Write(int weights, int indices, bool edited = false)
        {
            var scene = new SceneDocument();
            var root = scene.CreateGameObject("Rig");
            var child = root.CreateChild("Mesh");
            child.MeshId = scene.AddMesh("skin", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]).Id;
            child.MaterialId = scene.AddMaterial("white", Vector3.One).Id;
            var values = new List<SceneInfluence>();
            for (int i = 0; i < 3; i++)
            {
                values.Add(new SceneInfluence(i, 0, edited ? .75f : 1f));
                if (edited) values.Add(new SceneInfluence(i, 1, .25f));
            }
            child.SetDeformation([new SceneBone(root.Id, Matrix4x4.Identity), new SceneBone(child.Id, Matrix4x4.Identity)],
                values, [], root.Id);
            var dims = new byte[14];
            dims[12] = (byte)weights;
            dims[13] = (byte)indices;
            root.AddSnapshot(new ObjectSnapshot("AvatarMesh.skin", "Mesh",
                [SnapshotField.Scalar("dimensions", "byte[]", dims)]));
            using var output = new MemoryStream();
            PrefabBundleWriter.Write(output, scene, "skin", BundleTarget.StandaloneWindows64,
                BundleCompression.None, Profile);
            return output.Length;
        }
        Assert.True(Write(0, 1) < Write(2, 2));
        Assert.True(Write(2, 2) < Write(4, 4));
        Assert.Equal(Write(4, 4, true), Write(0, 1, true));
        Assert.Throws<InvalidDataException>(() => Write(4, 5));
    }

    [Fact]
    public void HonorsCapturedVertexStreamsAndChecksTheirShape()
    {
        long Write(byte[] streams)
        {
            var scene = new SceneDocument();
            var root = scene.CreateGameObject("Sample");
            root.MeshId = scene.AddMesh("triangle", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2],
                [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ]).Id;
            root.MaterialId = scene.AddMaterial("white", Vector3.One).Id;
            if (streams != null)
                root.AddSnapshot(new ObjectSnapshot("AvatarMesh.triangle", "Mesh",
                    [SnapshotField.Scalar("streams", "byte[]", streams)]));
            using var output = new MemoryStream();
            PrefabBundleWriter.Write(output, scene, "avatar", BundleTarget.StandaloneWindows64,
                BundleCompression.None, Profile);
            return output.Length;
        }
        var indices = new byte[14];
        long legacy = Write(null);
        Assert.Equal(legacy, Write(indices));
        indices[1] = 1;
        Assert.True(Write(indices) > legacy); // 36 bytes of positions need padding before the normals.
        indices[1] = 4;
        Assert.Throws<InvalidDataException>(() => Write(indices));
        Assert.Throws<InvalidDataException>(() => Write(new byte[13]));
    }

    [Fact]
    public void RendererSettingsAreScopedToAvatarExports()
    {
        var scene = Sample(SnapshotField.Reference("data", MaterialType, "base"));
        scene.Roots.Single().AddSnapshot(new ObjectSnapshot("Renderer.settings", "MeshRenderer", []));
        using var output = new MemoryStream();
        Assert.Throws<InvalidDataException>(() => PrefabBundleWriter.Write(output, scene, "avatar",
            BundleTarget.StandaloneWindows64, BundleCompression.None, Profile));
        Assert.Equal(0, output.Length);
        PrefabBundleWriter.Write(output, scene, "plain", BundleTarget.StandaloneWindows64);
        Assert.True(output.Length > 0);
    }

    static SceneDocument Sample(params SnapshotField[] slots)
    {
        var scene = new SceneDocument();
        var node = scene.AddNode("root", "Sample");
        node.MeshId = scene.AddMesh("face", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]).Id;
        node.MaterialId = scene.AddMaterial("base", Vector3.One).Id;
        scene.AddMaterial("overlay", Vector3.UnitY);
        node.AddSnapshot(new ObjectSnapshot("Renderer.materials", "MeshRenderer", [
            SnapshotField.Group("m_Materials", "vector", slots, MaterialType)]));
        return scene;
    }

    [Fact]
    public void RetainsExtraPassesAndNullSlotsOnlyInTheAvatarProfile()
    {
        var scene = Sample(SnapshotField.Reference("data", MaterialType, "base"),
            SnapshotField.Reference("data", MaterialType, "overlay"),
            SnapshotField.Reference("data", MaterialType, ""),
            SnapshotField.Reference("data", MaterialType, "base"));
        var plan = new PrefabPlan(scene, BundleTarget.StandaloneWindows64, allowAvatarRoot: true);
        var first = plan.Materials["base"];
        var second = plan.Materials["overlay"];
        Assert.NotEqual(first, second);
        Assert.Equal(new long[] { first, second, 0, first }, plan.Nodes["root"].MaterialSlots);
        var plain = new PrefabPlan(scene, BundleTarget.StandaloneWindows64);
        Assert.Single(plain.Materials);
        Assert.Single(plain.Nodes["root"].MaterialSlots);
    }

    [Fact]
    public void RejectsMissingOrIllTypedRendererReferences()
    {
        foreach (var invalid in new[] {
            SnapshotField.Reference("data", MaterialType, "missing"),
            SnapshotField.Reference("data", "PPtr<Mesh>", "base"),
            SnapshotField.Scalar("data", MaterialType, "base")
        })
            Assert.Throws<InvalidDataException>(() =>
                new PrefabPlan(Sample(invalid), BundleTarget.StandaloneWindows64, allowAvatarRoot: true));
    }
}
