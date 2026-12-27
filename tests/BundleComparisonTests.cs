// SPDX-License-Identifier: AGPL-3.0-or-later
using BundleCompatibility;
using Xunit;

public class BundleComparisonTests
{
    [Fact]
    public void DetectsSlotOrderAndChannelBoundaryChangesWhenFlattenedValuesMatch()
    {
        var expected = Sample();
        var actual = Sample();
        expected.nodes[1].slots = [0, 1];
        actual.nodes[1].slots = [1, 0];
        expected.meshes[0].indexCounts = [3, 0];
        actual.meshes[0].indexCounts = [0, 3];
        expected.meshes[0].uvCounts = [3, 0];
        actual.meshes[0].uvCounts = [0, 3];
        expected.meshes[0].uv = actual.meshes[0].uv = [0, 0, 0, 1, 1, 0];
        actual.nodes[1].rendererEnabled = true;
        var diff = new Comparison();
        diff.Compare(expected, actual);
        Assert.Equal(7, diff.differences.Count);
        Assert.Contains(diff.differences, d => d.StartsWith("nodes[1].slots[0]:"));
        Assert.Contains(diff.differences, d => d.StartsWith("meshes[0].indexCounts[1]:"));
        Assert.Contains(diff.differences, d => d.StartsWith("meshes[0].uvCounts[0]:"));
    }

    [Fact]
    public void DistinguishesMissingNormalMapFromZeroAndSignedStrength()
    {
        var expected = Sample();
        expected.hasNormalMap = true;
        var actual = Sample();
        var missing = new Comparison();
        missing.Compare(expected, actual);
        Assert.Contains(missing.differences, d => d.StartsWith("hasNormalMap:"));

        actual.hasNormalMap = true;
        actual.normalScale = -1;
        var strength = new Comparison();
        strength.Compare(expected, actual);
        Assert.Contains(strength.differences, d => d.StartsWith("normalScale:"));
    }

    static Snapshot Sample() => new()
    {
        asset = "Assets/Root.prefab",
        nodes =
        {
            new Node { name = "Root", parent = -1, components = ["Transform"],
                position = [0, 0, 0], rotation = [0, 0, 0, 1], scale = [1, 1, 1] },
            new Node { name = "Child", parent = 0, mesh = 0, material = 0,
                components = ["Transform", "MeshFilter", "MeshRenderer"],
                position = [0, 0, 0], rotation = [0, 0, 0, 1], scale = [1, 1, 1] }
        },
        meshes = { new Geometry { vertices = [0, 0, 0, 1, 0, 0, 0, 1, 0], triangles = [0, 1, 2] } },
        materials = { new Surface { shader = "Unlit/Color", color = [1, 0, 0, 1] } }
    };

    [Fact]
    public void RotationSignAndSmallRoundingAreEquivalent()
    {
        var value = Sample();
        value.nodes[0].rotation[3] = -1;
        value.meshes[0].vertices[0] = Comparison.Tolerance;
        var diff = new Comparison();
        diff.Compare(Sample(), value);
        Assert.Empty(diff.differences);
        Assert.Equal(32, diff.exactFloats);
        Assert.Equal(1, diff.withinTolerance);
        Assert.Equal(Comparison.Tolerance, diff.maxAcceptedError);
        Assert.Equal("meshes[0].vertices[0]", diff.maxAcceptedPath);
    }

    [Fact]
    public void ReportsAllChangedPathsIncludingMissingAndNonFiniteValues()
    {
        var value = Sample();
        value.nodes[1].parent = -1;
        value.nodes[1].position[2] = Comparison.Tolerance * 2;
        value.nodes[1].components[2] = "Missing";
        value.meshes[0].triangles = [0, 2];
        value.materials[0].color[2] = float.NaN;
        var diff = new Comparison();
        diff.Compare(Sample(), value);
        Assert.Equal(new[] { "nodes[1].parent", "nodes[1].components[2]", "nodes[1].position[2]",
            "meshes[0].triangles.count", "meshes[0].triangles[1]", "materials[0].color[2]" },
            diff.differences.Select(s => s.Split(':')[0]));
    }

    [Fact]
    public void EqualContentDoesNotHideBrokenSharing()
    {
        var expected = Sample();
        var actual = Sample();
        expected.nodes[0].mesh = actual.nodes[0].mesh = 0;
        actual.meshes.Add(Sample().meshes[0]);
        actual.nodes[1].mesh = 1;
        var diff = new Comparison();
        diff.Compare(expected, actual);
        Assert.Contains(diff.differences, d => d.StartsWith("nodes[1].mesh:"));
        Assert.Contains(diff.differences, d => d.StartsWith("meshes.count:"));
    }
}
