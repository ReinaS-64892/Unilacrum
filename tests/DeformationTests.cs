// SPDX-License-Identifier: AGPL-3.0-or-later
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
    public void NullBoneSlotRetainsWeightsAndPaletteOrder()
    {
        var scene = CreateScene(out var node);
        scene.AddNode("bone", "Bone");
        node.SetDeformation([new("", Matrix4x4.Identity), new("bone", Matrix4x4.Identity)],
            [new(0, 0, .25f), new(0, 1, .75f), new(1, 0, 1), new(2, 1, 1)], []);
        using var stream = new MemoryStream();
        ScenePackage.Write(stream, scene);
        stream.Position = 0;
        var restored = ScenePackage.Read(stream).Nodes.Single(n => n.Id == "model").Deformation!;
        Assert.Equal(new[] { "", "bone" }, restored.Bones.Select(b => b.NodeId));
        Assert.Equal(node.Deformation!.Influences, restored.Influences);
    }

    [Fact]
    public void DuplicateShapeNamesRetainIndependentFrameSequencesAndWeights()
    {
        var scene = CreateScene(out var node);
        Vector3[] values = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY];
        node.SetDeformation([], [], [
            new("Smile", 50, values, weight: 25),
            new("Smile", 100, values, weight: 25),
            new("Smile", 1, 100, values, weight: 75)]);
        using var stream = new MemoryStream();
        ScenePackage.Write(stream, scene);
        stream.Position = 0;
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, true))
        using (var manifest = zip.GetEntry("manifest.pb")!.Open())
        {
            var prefix = new byte[4];
            manifest.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 37 }, prefix);
        }
        stream.Position = 0;
        var frames = ScenePackage.Read(stream).Nodes.Single().Deformation.Frames;
        Assert.Equal(new[] { (0, 50f, 25f), (0, 100f, 25f), (1, 100f, 75f) },
            frames.Select(f => (f.NameOccurrence, f.FrameWeight, f.Weight)));
        foreach (int invalid in new[] { -1, 1, 2 })
        {
            node.SetDeformation([], [], [new("Smile", invalid, 100, values)]);
            Assert.Throws<InvalidDataException>(() => scene.Validate());
        }
    }

    [Fact]
    public void SparseFramesPreserveTinyDeltasEmptyChannelsAndRandomAccess()
    {
        var scene = new SceneDocument();
        var node = scene.AddNode("model", "Model");
        var points = Enumerable.Range(0, 4096).Select(i => new Vector3(i, i % 2, 0)).ToArray();
        node.MeshId = scene.AddMesh("mesh", points, [0, 1, 2]).Id;
        node.MaterialId = scene.AddMaterial("mat", Vector3.One).Id;
        var values = new Vector3[points.Length];
        values[0] = Vector3.UnitX;
        values[18] = new Vector3(float.Epsilon, -1e-17f, 0);
        values[^1] = Vector3.UnitZ;
        var zeros = new Vector3[points.Length];
        node.SetDeformation([], [], [new("shape", 100, values, zeros)]);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Read, true))
        {
            Assert.True(zip.GetEntry("scene.pb").Length < points.Length * 12 + 512);
            using var manifest = zip.GetEntry("manifest.pb").Open();
            var prefix = new byte[4];
            manifest.ReadExactly(prefix);
            Assert.Equal(new byte[] { 8, 1, 16, 13 }, prefix);
        }
        bytes.Position = 0;
        var frame = ScenePackage.Read(bytes).Nodes.Single().Deformation.Frames.Single();
        Assert.Equal(values, frame.DeltaVertices);
        Assert.Equal(values[18], frame.DeltaVertices[18]);
        Assert.Equal(Vector3.Zero, frame.DeltaVertices[19]);
        Assert.Equal(values[^1], frame.DeltaVertices[^1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => frame.DeltaVertices[points.Length]);
        Assert.Equal(zeros, frame.DeltaNormals);
        Assert.Empty(frame.DeltaTangents);
    }

    [Theory]
    [InlineData(1)] // duplicate
    [InlineData(0)] // out of order
    [InlineData(64)] // past last vertex
    public void RejectsMalformedSparseIndices(byte lastIndex)
    {
        var scene = new SceneDocument();
        var node = scene.AddNode("model", "Model");
        node.MeshId = scene.AddMesh("mesh", new Vector3[64], [0, 1, 2]).Id;
        node.MaterialId = scene.AddMaterial("mat", Vector3.One).Id;
        var deltas = new Vector3[64];
        deltas[1] = deltas[63] = Vector3.UnitX;
        node.SetDeformation([], [], [new("frame", 100, deltas)]);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Update, true))
        using (var entry = zip.GetEntry("scene.pb").Open())
        {
            var data = new byte[entry.Length];
            entry.ReadExactly(data);
            // SparseDeltas count=64, packed indices=[1,63], then six packed floats.
            int offset = data.AsSpan().IndexOf(new byte[] { 8, 64, 18, 2, 1, 63, 26, 24 });
            Assert.True(offset >= 0);
            entry.Position = offset + 5;
            entry.WriteByte(lastIndex);
        }
        bytes.Position = 0;
        var error = Assert.Throws<InvalidDataException>(() => ScenePackage.Read(bytes));
        Assert.Contains("sparse blend shape index", error.Message);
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

    [Theory]
    [InlineData(50f)]
    [InlineData(40f)]
    public void BlendFramesPreserveOrderWithEqualOrDecreasingWeights(float secondWeight)
    {
        var scene = CreateScene(out var node);
        Vector3[] first = [Vector3.UnitX, Vector3.Zero, Vector3.Zero];
        Vector3[] second = [Vector3.UnitY, Vector3.Zero, Vector3.Zero];
        node.SetDeformation([], [], [new("shape", 50, first), new("shape", secondWeight, second)]);

        using var stream = new MemoryStream();
        ScenePackage.Write(stream, scene);
        stream.Position = 0;
        var frames = ScenePackage.Read(stream).Nodes.Single().Deformation.Frames;
        Assert.Equal(new[] { ("shape", 0, 50f), ("shape", 0, secondWeight) },
            frames.Select(f => (f.Name, f.NameOccurrence, f.FrameWeight)));
        Assert.Equal(first, frames[0].DeltaVertices);
        Assert.Equal(second, frames[1].DeltaVertices);
    }

    [Fact]
    public void BlendFramesRequireValidLengthsFiniteValuesAndConsistentRendererWeights()
    {
        var scene = CreateScene(out var node);
        Vector3[] deltas = [Vector3.Zero, Vector3.Zero, Vector3.Zero];
        var first = new SceneBlendFrame("shape", 50, deltas);
        foreach (var frame in new SceneBlendFrame[]
        {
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
