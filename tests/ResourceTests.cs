using System.IO.Compression;
using System.Numerics;
using Unilacrum;
using Xunit;

public class ResourceTests
{
    private static readonly Vector3[] Points = [Vector3.Zero, Vector3.UnitY, Vector3.UnitX];

    [Fact]
    public void EmbeddedRgbaTextureKeepsMipLevelsAndSharedBinding()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Grid");
        scene.AddMesh("triangle", Points, [0, 1, 2]);
        var binding = new SceneTextureBinding("grid", "DiffuseColor", "Grid.png", "UVMap", Matrix3x2.Identity);
        foreach (var name in new[] { "left", "right" })
        {
            var node = root.CreateChild(name);
            node.MeshId = "triangle";
            node.MaterialId = scene.AddMaterial(name, Vector3.One, [binding]).Id;
        }
        var target = Unilacrum.AssetBundle.BundleTarget.StandaloneLinux64;
        Assert.Throws<NotSupportedException>(() => new Unilacrum.AssetBundle.PrefabPlan(scene, target));
        var pixels = Enumerable.Range(0, 20).Select(i => (byte)i).ToArray();
        scene.AddTexture("grid", "Grid", 2, 2, pixels, 2, true, TextureWrap.Clamp, TextureWrap.Mirror,
            TextureFilter.Trilinear, 4, -.5f);
        pixels[0] = 42;
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Read, true))
        using (var stream = zip.GetEntry("manifest.pb").Open())
        {
            var prefix = new byte[4];
            stream.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 36 }, prefix);
        }
        bytes.Position = 0;
        var copy = ScenePackage.Read(bytes);
        var image = copy.Textures["grid"];
        Assert.Equal("Grid", image.Name);
        Assert.Equal((2, 2, 2, true), (image.Width, image.Height, image.MipCount, image.Linear));
        Assert.Equal((TextureWrap.Clamp, TextureWrap.Mirror, TextureFilter.Trilinear, 4, -.5f),
            (image.WrapU, image.WrapV, image.Filter, image.Aniso, image.MipBias));
        Assert.Equal(Enumerable.Range(0, 20).Select(i => (byte)i), image.Rgba32.ToArray());
        var plan = new Unilacrum.AssetBundle.PrefabPlan(copy, target);
        Assert.Equal("grid", Assert.Single(plan.Textures).Key);
        using var bundle = new MemoryStream();
        Unilacrum.AssetBundle.PrefabBundleWriter.Write(bundle, copy, "grid", target);
        Assert.True(bundle.Length > 0);
        Assert.Throws<InvalidDataException>(() => copy.AddTexture("grid", "Other", 1, 1, new byte[4]));
    }

    [Fact]
    public void RejectsInvalidTextureDataBeforeRegistration()
    {
        var scene = new SceneDocument();
        Assert.Throws<InvalidDataException>(() => scene.AddTexture("t", "T", 0, 1, []));
        Assert.Throws<InvalidDataException>(() => scene.AddTexture("t", "T", 1, 1, new byte[8], 2));
        Assert.Throws<InvalidDataException>(() => scene.AddTexture("t", "T", int.MaxValue, int.MaxValue, []));
        Assert.Throws<InvalidDataException>(() => scene.AddTexture("t", "T", 2, 2, new byte[16], 2));
        Assert.Throws<InvalidDataException>(() => scene.AddTexture("t", "T", 1, 1, new byte[4], mipBias: float.NaN));
        Assert.Empty(scene.Textures);
    }

    [Theory]
    [InlineData("NormalMap", -1f)]
    [InlineData("Bump", 0f)]
    [InlineData("NormalMap", 2f)]
    public void NormalMapPreservesSignedScale(string property, float scale)
    {
        var scene = new SceneDocument();
        var binding = new SceneTextureBinding("grid", property, "Grid.png", "UVMap", Matrix3x2.Identity);
        scene.AddStandardMaterial("mapped", Vector3.One, .5f, scale, [binding]);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 44);
        var mapped = copy.Materials["mapped"];
        Assert.Equal(scale, mapped.NormalScale);
        Assert.Equal(property, Assert.Single(mapped.Textures).Property);
        Assert.Throws<InvalidDataException>(() => scene.AddStandardMaterial("bad", Vector3.One, 0, float.NaN, [binding]));
        Assert.Throws<InvalidDataException>(() => scene.AddStandardMaterial("bad", Vector3.One, 0, 1, []));
        Assert.Throws<InvalidDataException>(() => scene.AddStandardMaterial("bad", Vector3.One, 0, 1, [binding, binding]));
    }

    [Fact]
    public void MaterialTilingPreservesTheOriginalAffineTransform()
    {
        var scene = new SceneDocument();
        var matrix = Matrix3x2.CreateRotation(.5f);
        var transform = new Vector4(-2, 0, .25f, -.125f);
        var binding = new SceneTextureBinding("grid", "DiffuseColor", "Grid.png", "UVMap", matrix, transform);
        scene.AddMaterial("texture", Vector3.One, [binding]);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 43);
        var saved = Assert.Single(copy.Materials["texture"].Textures);
        Assert.Equal(matrix, saved.UVToTexture);
        Assert.Equal(new Matrix3x2(-2, 0, 0, 0, .25f, -.125f), saved.MaterialUVTransform);
        Assert.Throws<InvalidDataException>(() => new SceneTextureBinding(
            "grid", "DiffuseColor", "Grid.png", "UVMap", matrix, new Vector4(float.NaN)));
    }

    [Fact]
    public void TextureBindingsAndOpacitySurviveExchange()
    {
        var scene = new SceneDocument();
        var matrix = Matrix3x2.CreateRotation(.3f) * Matrix3x2.CreateTranslation(1, 2);
        var binding = new SceneTextureBinding("a", "DiffuseColor", "image.png", "uv", matrix, true, false, true);
        scene.AddMaterial("mat", Vector3.One, [binding], .25f);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        var copy = ScenePackage.Read(bytes);
        var material = copy.Materials["mat"];
        Assert.Equal(.25f, material.Opacity);
        var texture = Assert.Single(material.Textures);
        Assert.Equal(("a", "DiffuseColor", "image.png", "uv"),
            (texture.Id, texture.Property, texture.FileName, texture.UVSet));
        Assert.Equal(matrix, texture.UVToTexture);
        Assert.Equal(matrix, texture.MaterialUVTransform);
        Assert.True(texture.ClampU && !texture.ClampV && texture.Embedded);
        Assert.Throws<NotSupportedException>(() => Unilacrum.Yaml.SceneYaml.Export(copy, "Image.prefab"));
        Assert.Throws<InvalidDataException>(() => scene.AddMaterial("bad", Vector3.One, [], float.NaN));
        Assert.Throws<InvalidDataException>(() => new SceneTextureBinding("a", "p", "../image.png", "", matrix));
        Assert.Throws<InvalidDataException>(() => new SceneTextureBinding("a", "p", "a.png", "", Matrix3x2.CreateScale(float.NaN)));
    }

    [Fact]
    public void ExternalMaterialSurvivesPackageAndYamlWithoutCreatingMaterialAsset()
    {
        const string guid = "1234567890abcdef1234567890abcdef";
        var scene = new SceneDocument();
        var node = scene.AddNode("node", "Triangle");
        node.MeshId = scene.AddMesh("tri", Points, [0, 1, 2]).Id;
        node.MaterialId = scene.AddExternalMaterial("linked", guid, -1234, 3).Id;
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        var copy = ScenePackage.Read(bytes);
        var link = copy.Materials["linked"].External;
        Assert.Equal(guid, link.Guid);
        Assert.Equal(-1234L, link.FileId);
        Assert.Equal(3, link.Type);
        var files = Unilacrum.Yaml.SceneYaml.Export(copy, "Triangle.prefab");
        Assert.Equal(2, files.Count);
        Assert.Contains("{fileID: -1234, guid: " + guid + ", type: 3}", files[0].Content.Source);
        Assert.Throws<InvalidDataException>(() => scene.AddExternalMaterial("bad", guid, 0));
        Assert.Throws<InvalidDataException>(() => scene.AddExternalMaterial("bad", "invalid", 1));
    }

    [Fact]
    public void SharedTriangleAndColorSurviveExchange()
    {
        var scene = new SceneDocument();
        var mesh = scene.AddMesh("tri", Points, [0, 1, 2]);
        var mat = scene.AddMaterial("orange", new Vector3(1, .5f, 0));
        foreach (var id in new[] { "a", "b" })
        {
            var node = scene.AddNode(id, id);
            node.MeshId = mesh.Id;
            node.MaterialId = mat.Id;
        }
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        var copy = ScenePackage.Read(bytes);
        Assert.Single(copy.Meshes);
        Assert.Single(copy.Materials);
        Assert.Equal(2, copy.Nodes.Count);
        foreach (var node in copy.Nodes)
        {
            var restored = copy.Meshes[node.MeshId];
            Assert.Equal(Points, restored.Vertices);
            Assert.Equal(new[] { 0, 1, 2 }, restored.Triangles);
            Assert.Equal(new[] { 3 }, restored.SubMeshIndexCounts);
            Assert.Equal(new[] { mat.Id }, node.MaterialIds);
            Assert.Empty(restored.Normals);
            Assert.Empty(restored.Tangents);
            Assert.Empty(restored.Colors);
            Assert.Empty(restored.UV0);
            Assert.Equal(mat.BaseColor, copy.Materials[node.MaterialId].BaseColor);
        }
    }

    [Fact]
    public void VertexAttributesSurviveExchange()
    {
        var scene = new SceneDocument();
        Vector3[] normals = [Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ];
        Vector4[] tangents = [new(0, 1, 0, -1), new(0, 0, 1, 1), new(1, 0, 0, -1)];
        Vector4[] colors = [new(1, 0, 0, 1), new(0, 1, 0, .5f), new(0, 0, 1, 0)];
        Vector2[] uv0 = [new(.25f, -.5f), new(1, 0), new(0, 2)];
        scene.AddMesh("all", Points, [0, 1, 2], normals, tangents, colors, uv0);
        scene.AddMesh("uv", Points, [0, 1, 2], null, uv0: uv0);

        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 7);
        var all = copy.Meshes["all"];
        Assert.Equal(normals, all.Normals);
        Assert.Equal(tangents, all.Tangents);
        Assert.Equal(colors, all.Colors);
        Assert.Equal(uv0, all.UV0);
        var uv = copy.Meshes["uv"];
        Assert.Empty(uv.Normals);
        Assert.Empty(uv.Tangents);
        Assert.Empty(uv.Colors);
        Assert.Equal(uv0, uv.UV0);
    }

    [Fact]
    public void SubMeshesMaterialsAndSparseUVsSurviveExchange()
    {
        var scene = new SceneDocument();
        int[] triangles = [0, 1, 2, 2, 1, 0];
        int[] counts = [3, 0, 3];
        Vector2[] uv1 = [new(1, .1f), new(1, .2f), new(1, .3f)];
        Vector2[] uv7 = [new(7, .1f), new(7, .2f), new(7, .3f)];
        scene.AddMesh("mesh", Points, triangles, null, null, null, null, counts,
            new Dictionary<int, IReadOnlyList<Vector2>> { [7] = uv7, [1] = uv1 });
        scene.AddMaterial("red", Vector3.UnitX);
        scene.AddMaterial("blue", Vector3.UnitZ);
        var node = scene.AddNode("a", "A");
        node.MeshId = "mesh";
        node.SetMaterials(["red", "blue", "red"]);

        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 8);
        var mesh = copy.Meshes["mesh"];
        var restored = Assert.Single(copy.Nodes);
        Assert.Equal(triangles, mesh.Triangles);
        Assert.Equal(counts, mesh.SubMeshIndexCounts);
        Assert.Empty(mesh.UV0);
        Assert.Equal(uv1, mesh.GetUVs(1));
        Assert.Empty(mesh.GetUVs(2));
        Assert.Equal(uv7, mesh.GetUVs(7));
        Assert.Throws<ArgumentOutOfRangeException>(() => mesh.GetUVs(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => mesh.GetUVs(8));
        Assert.Equal("red", restored.MaterialId);
        Assert.Equal(new[] { "red", "blue", "red" }, restored.MaterialIds);
        restored.MaterialId = "blue";
        Assert.Equal(new[] { "blue" }, restored.MaterialIds);
        restored.SetMaterials([]);
        Assert.Empty(restored.MaterialIds);
    }

    [Fact]
    public void InvalidSubMeshCountsAndAdditionalUVsAreRejected()
    {
        var scene = new SceneDocument();
        int[] triangles = [0, 1, 2];
        foreach (int[] counts in new[] { new[] { -3, 6 }, new[] { 2, 1 }, new[] { 0 }, new[] { 6 } })
            Assert.Throws<InvalidDataException>(() =>
                scene.AddMesh("m", Points, triangles, null, null, null, null, counts, null));
        foreach (int channel in new[] { 0, 8 })
            Assert.Throws<InvalidDataException>(() =>
                scene.AddMesh("m", Points, triangles, null, null, null, null, null,
                    new Dictionary<int, IReadOnlyList<Vector2>> { [channel] = [Vector2.Zero] }));
        foreach (Vector2[] uvs in new[] { new[] { Vector2.Zero },
            new[] { Vector2.Zero, new Vector2(0, float.NaN), Vector2.Zero } })
            Assert.Throws<InvalidDataException>(() =>
                scene.AddMesh("m", Points, triangles, null, null, null, null, null,
                    new Dictionary<int, IReadOnlyList<Vector2>> { [1] = uvs }));
        Assert.Empty(scene.Meshes);
    }

    [Fact]
    public void EachEmbeddedSubMeshRequiresOneResolvedMaterial()
    {
        var scene = new SceneDocument();
        scene.AddMesh("mesh", Points, [0, 1, 2, 2, 1, 0], null, null, null, null, [3, 3], null);
        scene.AddMaterial("red", Vector3.UnitX);
        var node = scene.AddNode("a", "A");
        node.MeshId = "mesh";
        node.MaterialId = "red";
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        node.SetMaterials(["red", "red", "red"]);
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        node.SetMaterials(["red", "missing"]);
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        node.SetMaterials(["red", "red"]);
        Assert.Single(scene.Validate());
    }

    private static SceneDocument ReadPackage(MemoryStream bytes, byte minor)
    {
        bytes.Position = 0;
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Read, leaveOpen: true))
        using (var manifest = archive.GetEntry("manifest.pb")!.Open())
        {
            var prefix = new byte[4];
            manifest.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, minor }, prefix);
        }
        bytes.Position = 0;
        return ScenePackage.Read(bytes);
    }

    [Fact]
    public void VertexAttributesRequireFiniteValuesAndOneEntryPerVertex()
    {
        var scene = new SceneDocument();
        int[] triangles = [0, 1, 2];
        Assert.Throws<InvalidDataException>(() => scene.AddMesh("m", Points, triangles, [Vector3.UnitZ]));
        Assert.Throws<InvalidDataException>(() => scene.AddMesh("m", Points, triangles, null, [Vector4.One]));
        Assert.Throws<InvalidDataException>(() => scene.AddMesh("m", Points, triangles, null, colors: [Vector4.One]));
        Assert.Throws<InvalidDataException>(() => scene.AddMesh("m", Points, triangles, null, uv0: [Vector2.Zero]));
        Assert.Throws<InvalidDataException>(() => scene.AddMesh("m", Points, triangles,
            [Vector3.UnitZ, new Vector3(float.PositiveInfinity), Vector3.UnitZ]));
        Assert.Throws<InvalidDataException>(() => scene.AddMesh("m", Points, triangles, null,
            [Vector4.One, new Vector4(1, 0, 0, float.NaN), Vector4.One]));
        Assert.Throws<InvalidDataException>(() => scene.AddMesh("m", Points, triangles, null,
            colors: [Vector4.One, new Vector4(1, 1, 1, float.NegativeInfinity), Vector4.One]));
        Assert.Throws<InvalidDataException>(() => scene.AddMesh("m", Points, triangles, null,
            uv0: [Vector2.Zero, new Vector2(0, float.NaN), Vector2.Zero]));
        Assert.Empty(scene.Meshes);
    }

    [Theory]
    [InlineData(SceneEmissionMode.Disabled)]
    [InlineData(SceneEmissionMode.Realtime)]
    [InlineData(SceneEmissionMode.Baked)]
    public void SharedEmissionMapPreservesExplicitMode(SceneEmissionMode mode)
    {
        var scene = new SceneDocument();
        var node = scene.CreateGameObject("Mapped");
        node.MeshId = scene.AddMesh("mesh", Points, [0, 1, 2]).Id;
        var diffuse = new SceneTextureBinding("grid", "DiffuseColor", "Grid.png", "UVMap", Matrix3x2.Identity);
        var emission = new SceneTextureBinding("grid", "EmissiveColor", "Grid.png", "UVMap", Matrix3x2.Identity);
        scene.AddTexture("grid", "Grid", 1, 1, new byte[4]);
        node.MaterialId = scene.AddHdrMaterial("mapped", Vector3.One, Vector4.One, mode, [diffuse, emission]).Id;
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 41);
        var mapped = copy.Materials["mapped"];
        Assert.Equal(mode, mapped.EmissionMode);
        Assert.Equal(mode != SceneEmissionMode.Disabled, mapped.EmitsLight);
        var target = Unilacrum.AssetBundle.BundleTarget.StandaloneLinux64;
        Assert.Single(new Unilacrum.AssetBundle.PrefabPlan(copy, target).Textures);
        Assert.Throws<InvalidDataException>(() =>
            scene.AddHdrMaterial("invalid", Vector3.One, Vector4.One, (SceneEmissionMode)99));
        scene.AddMaterial("duplicate", Vector3.One, [emission, emission]);
        Assert.Throws<NotSupportedException>(() => new Unilacrum.AssetBundle.PrefabPlan(scene, target));
    }

    [Fact]
    public void StandardSmoothnessKeepsZeroAndAboveOneDistinctFromUnset()
    {
        var scene = new SceneDocument();
        scene.AddMaterial("plain", Vector3.One);
        scene.AddStandardMaterial("rough", Vector3.One, 0);
        scene.AddStandardMaterial("polished", Vector3.One, 1.6f, opacity: .8f, emissionColor: Vector4.One);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 42);
        Assert.Null(copy.Materials["plain"].Smoothness);
        Assert.Equal(0f, copy.Materials["rough"].Smoothness);
        Assert.Equal(1.6f, copy.Materials["polished"].Smoothness);
        Assert.Equal(.8f, copy.Materials["polished"].Opacity);
        Assert.True(copy.Materials["polished"].EmitsLight);
        foreach (float invalid in new[] { -1f, float.PositiveInfinity, float.NaN })
            Assert.Throws<InvalidDataException>(() => scene.AddStandardMaterial("bad", Vector3.One, invalid));
        var opaque = new SceneDocument();
        opaque.AddStandardMaterial("smooth", Vector3.One, .5f);
        Assert.Throws<NotSupportedException>(() => Unilacrum.Yaml.SceneYaml.Export(opaque, "Smooth.prefab"));
    }

    [Fact]
    public void EmissionPreservesHdrAlphaIndependentlyOfOpacity()
    {
        var scene = new SceneDocument();
        var rgba = new Vector4(2.4f, .75f, .3f, 3);
        scene.AddHdrMaterial("glow", Vector3.One, rgba, opacity: .8f);
        scene.AddHdrMaterial("off", Vector3.One, Vector4.Zero);
        scene.AddMaterial("plain", Vector3.One);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 40);
        var glow = copy.Materials["glow"];
        Assert.Equal(rgba, glow.EmissionColor);
        Assert.True(glow.EmitsLight);
        Assert.Equal(.8f, glow.Opacity);
        Assert.Equal(Vector4.Zero, copy.Materials["off"].EmissionColor);
        Assert.False(copy.Materials["off"].EmitsLight);
        Assert.Null(copy.Materials["plain"].EmissionColor);
        foreach (float invalid in new[] { -1f, float.PositiveInfinity, float.NaN })
            Assert.Throws<InvalidDataException>(() => scene.AddHdrMaterial("bad", Vector3.One, new Vector4(1, 1, 1, invalid)));
        var opaque = new SceneDocument();
        opaque.AddHdrMaterial("glow", Vector3.One, rgba);
        Assert.Throws<NotSupportedException>(() => Unilacrum.Yaml.SceneYaml.Export(opaque, "Glow.prefab"));
    }

    [Fact]
    public void HdrColorOnlyRequiresNewMinorWhenAChannelExceedsOne()
    {
        var scene = new SceneDocument();
        var node = scene.CreateGameObject("Triangle");
        node.MeshId = scene.AddMesh("mesh", Points, [0, 1, 2]).Id;
        node.MaterialId = scene.AddHdrMaterial("white", Vector3.One).Id;
        using var ordinary = new MemoryStream();
        ScenePackage.Write(ordinary, scene);
        ReadPackage(ordinary, 1);
        var color = new Vector3(2, .25f, 1.125f);
        node.MaterialId = scene.AddHdrMaterial("bright", color, opacity: .5f).Id;
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        var copy = ReadPackage(bytes, 39);
        Assert.Equal(color, copy.Materials["bright"].BaseColor);
        Assert.Equal(.5f, copy.Materials["bright"].Opacity);
        foreach (float invalid in new[] { -1f, float.PositiveInfinity, float.NegativeInfinity, float.NaN })
            Assert.Throws<InvalidDataException>(() => copy.AddHdrMaterial("bad", new Vector3(invalid, 1, 1)));
        Assert.Throws<InvalidDataException>(() => copy.AddHdrMaterial("bad", color, opacity: 2));
        Assert.Throws<InvalidDataException>(() => copy.AddMaterial("bad", color));
        Assert.False(copy.Materials.ContainsKey("bad"));

        // Before 1.39 the same payload was invalid. Keep rejecting it even
        // when a package contains valid mesh and material references.
        bytes.Position = 0;
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Update, leaveOpen: true))
        using (var manifest = archive.GetEntry("manifest.pb")!.Open())
        {
            manifest.Position = 3;
            manifest.WriteByte(38);
        }
        bytes.Position = 0;
        Assert.Throws<InvalidDataException>(() => ScenePackage.Read(bytes));
    }

    [Fact]
    public void InvalidDataCannotBeRegistered()
    {
        var scene = new SceneDocument();
        foreach (var indices in new[] { new[] { 0, 1 }, new[] { 0, -1, 2 }, new[] { 0, 1, 3 } })
            Assert.Throws<InvalidDataException>(() => scene.AddMesh("m", Points, indices));
        Assert.Throws<InvalidDataException>(() => scene.AddMesh("m",
            [Vector3.Zero, Vector3.One, new Vector3(float.NaN)], [0, 1, 2]));
        Assert.Throws<InvalidDataException>(() => scene.AddMaterial("c", new Vector3(float.NaN)));
        Assert.Throws<InvalidDataException>(() => scene.AddMaterial("c", new Vector3(2)));
        Assert.Empty(scene.Meshes);
        Assert.Empty(scene.Materials);
        scene.AddMesh("m", Points, [0, 1, 2]);
        Assert.Throws<InvalidDataException>(() => scene.AddMesh("m", Points, [0, 2, 1]));
    }

    [Fact]
    public void ReferencesMustResolveBeforeWriting()
    {
        var scene = new SceneDocument();
        var node = scene.AddNode("a", "A");
        node.MeshId = "missing";
        using var bytes = new MemoryStream();
        Assert.Throws<InvalidDataException>(() => ScenePackage.Write(bytes, scene));
        node.MeshId = scene.AddMesh("tri", Points, [0, 1, 2]).Id;
        Assert.Throws<InvalidDataException>(() => ScenePackage.Write(bytes, scene));
        Assert.Equal(0, bytes.Length);
    }
}
