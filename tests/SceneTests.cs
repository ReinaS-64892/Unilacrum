// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum;
using Xunit;
using System.Numerics;

public class SceneTests
{
    [Fact]
    public void ParentsComeFirstAndSiblingOrderIsStable()
    {
        var scene = new SceneDocument();
        var first = scene.AddNode("b", "same", "root");
        var second = scene.AddNode("a", "same", "root");
        var root = scene.AddNode("root", "");
        Assert.Equal(new[] { root, first, second }, scene.Validate());
        Assert.Equal(Quaternion.Identity, root.LocalRotation);
        Assert.Equal(Vector3.One, first.LocalScale);
    }

    [Theory]
    [InlineData("b", "a")]
    [InlineData("missing", null)]
    [InlineData("a", null)]
    public void InvalidParents(string parent, string other)
    {
        var scene = new SceneDocument();
        scene.AddNode("a", "", parent);
        scene.AddNode("b", "", other);
        Assert.Throws<InvalidDataException>(() => scene.Validate());
    }

    [Fact]
    public void RejectsInvalidTransformsAndDuplicateIds()
    {
        var scene = new SceneDocument();
        var node = scene.AddNode("id", "");
        node.LocalRotation = default;
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        node.LocalRotation = Quaternion.Identity;
        node.LocalScale = new Vector3(float.NaN);
        Assert.Throws<InvalidDataException>(() => scene.Validate());
        node.LocalScale = Vector3.One;
        scene.AddNode("id", "");
        Assert.Throws<InvalidDataException>(() => scene.Validate());
    }
}
