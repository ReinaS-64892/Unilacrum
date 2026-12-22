using System.IO.Compression;
using System.Numerics;
using Unilacrum;
using Xunit;

public class DeformationTests
{
    private static SceneDocument CreateScene(out SceneNode node)
    {
        var scene = new SceneDocument();
        node = scene.AddNode("model", "Model");
        node.MeshId = scene.AddMesh("mesh", [Vector3.Zero, Vector3.UnitY, Vector3.UnitX], [0, 1, 2]).Id;
        node.MaterialId = scene.AddMaterial("mat", Vector3.One).Id;
        return scene;
    }

    [Fact]
    public void SkinAndBlendFramesSurviveExchange()
    {
        var scene = CreateScene(out var node);
        var bindPose = Matrix4x4.CreateRotationY(.35f) * Matrix4x4.CreateTranslation(2, 3, 4);
        Vector3[] deltas = [Vector3.Zero, new Vector3(.1f, .2f, .3f), Vector3.Zero];
        Vector3[] normals = [Vector3.Zero, Vector3.UnitX, Vector3.Zero];
        Vector3[] tangents = [Vector3.Zero, Vector3.UnitY, Vector3.Zero];
        node.SetDeformation([new("spine", Matrix4x4.Identity), new("head", bindPose)],
            [new(0, 0, .25f), new(0, 1, .75f), new(2, 0, 1)],
            [new("smile", 40, deltas, normals, tangents, 25), new("smile", 100, deltas, weight: 25)], "root");
        scene.AddNode("root", "Root");
        scene.AddNode("spine", "Spine", "root");
        scene.AddNode("head", "Head", "spine");

        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Read, leaveOpen: true))
        using (var manifest = archive.GetEntry("manifest.pb")!.Open())
        {
            var prefix = new byte[4];
            manifest.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 9 }, prefix);
        }
        bytes.Position = 0;
        var copy = ScenePackage.Read(bytes);
        var restored = Assert.Single(copy.Nodes, n => n.Id == "model").Deformation!;
        Assert.Equal("root", restored.RootBoneId);
        Assert.Equal(new[] { "spine", "head" }, restored.Bones.Select(b => b.NodeId));
        Assert.Equal(bindPose, restored.Bones[1].BindPose);
        Assert.Equal(new[] { (0, 0, .25f), (0, 1, .75f), (2, 0, 1f) },
            restored.Influences.Select(i => (i.Vertex, i.Bone, i.Weight)));
        Assert.Equal(new[] { ("smile", 40f, 25f), ("smile", 100f, 25f) },
            restored.Frames.Select(f => (f.Name, f.FrameWeight, f.Weight)));
        Assert.Equal(deltas, restored.Frames[0].DeltaVertices);
        Assert.Equal(normals, restored.Frames[0].DeltaNormals);
        Assert.Equal(tangents, restored.Frames[0].DeltaTangents);
        Assert.Empty(restored.Frames[1].DeltaNormals);
        Assert.Empty(restored.Frames[1].DeltaTangents);
    }

    [Fact]
    public void MorphOnlyFramesCanBeEditedAndCleared()
    {
        var scene = CreateScene(out var node);
        Assert.Null(node.Deformation);
        Vector3[] deltas = [Vector3.Zero, Vector3.UnitX, Vector3.Zero];
        var frame = new SceneBlendFrame("shape", -100, deltas, weight: -25);
        node.SetDeformation([], [], [frame]);
        deltas[1] = Vector3.One;
        Assert.Single(scene.Validate());
        var deformation = node.Deformation!;
        Assert.Empty(deformation.Bones);
        Assert.Empty(deformation.Influences);
        Assert.Null(deformation.RootBoneId);
        Assert.Equal(Vector3.UnitX, Assert.Single(deformation.Frames).DeltaVertices[1]);
        node.SetDeformation([], [], []);
        Assert.Null(node.Deformation);
    }

    [Fact]
    public void SkinningRequiresValidReferencesAndWeights()
    {
        var scene = CreateScene(out var node);
        scene.AddNode("bone", "Bone");
        SceneBone[] bones = [new("bone", Matrix4x4.Identity)];
        node.SetDeformation([new("missing", Matrix4x4.Identity)], [new(0, 0, 1)], []);
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        node.SetDeformation(bones, [new(0, 0, 1)], [], "missing");
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        var nonFinite = Matrix4x4.Identity;
        nonFinite.M41 = float.NaN;
        node.SetDeformation([new("bone", nonFinite)], [new(0, 0, 1)], []);
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        foreach (var influence in new SceneInfluence[] { new(3, 0, 1), new(0, 1, 1), new(0, 0, -1),
            new(0, 0, float.PositiveInfinity), new(0, 0, .5f) })
        {
            node.SetDeformation(bones, [influence], []);
            Assert.Throws<InvalidDataException>(() => scene.Validate());
        }
    }

    [Fact]
    public void BlendFramesRequireValidLengthsFiniteValuesAndIncreasingFrameWeights()
    {
        var scene = CreateScene(out var node);
        Vector3[] deltas = [Vector3.Zero, Vector3.Zero, Vector3.Zero];
        var first = new SceneBlendFrame("shape", 50, deltas);
        foreach (var frame in new SceneBlendFrame[]
        {
            new("shape", 50, deltas),
            new("shape", 40, deltas),
            new("shape", 100, deltas, weight: 25),
            new("other", float.NaN, deltas),
            new("other", 100, deltas, weight: float.PositiveInfinity),
            new("other", 100, [Vector3.Zero]),
            new("other", 100, deltas, deltaNormals: [Vector3.Zero]),
            new("other", 100, deltas, deltaTangents: [Vector3.Zero, new Vector3(float.NaN), Vector3.Zero])
        })
        {
            node.SetDeformation([], [], [first, frame]);
            Assert.Throws<InvalidDataException>(() => scene.Validate());
        }
    }
}
