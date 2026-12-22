using System.IO.Compression;
using System.Numerics;
using Unilacrum;
using Xunit;

public class ResourceTests
{
    private static readonly Vector3[] Points = [Vector3.Zero, Vector3.UnitY, Vector3.UnitX];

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
        bytes.Position = 0;
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Read, leaveOpen: true))
        using (var manifest = archive.GetEntry("manifest.pb")!.Open())
        {
            var prefix = new byte[4];
            manifest.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 7 }, prefix);
        }
        bytes.Position = 0;
        var copy = ScenePackage.Read(bytes);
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
