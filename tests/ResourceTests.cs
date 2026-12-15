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
            Assert.Equal(mat.BaseColor, copy.Materials[node.MaterialId].BaseColor);
        }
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
