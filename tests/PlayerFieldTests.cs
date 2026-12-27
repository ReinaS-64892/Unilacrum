// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum;
using Field = Unilacrum.AssetBundle.TypeTree.PlayerField;
using Xunit;

public class PlayerFieldTests
{
    [Fact]
    public void ChecksElementTypeEvenForAnEmptyArray()
    {
        var list = new Field("vector", "colliders", -1, element: new Field("PPtr<Collider>", "data", 12));
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var invalid = SnapshotField.Group("colliders", "vector", [], "PPtr<Transform>");
        Assert.Throws<InvalidDataException>(() => list.Encode(writer, invalid));
        Assert.Equal(0, stream.Length);
        list.Encode(writer, SnapshotField.Group("colliders", "vector", [], "PPtr<Collider>"));
        Assert.Equal(4, stream.Length);
    }

    [Fact]
    public void OnlyResolvesTypedReferences()
    {
        var link = new Field("PPtr<Transform>", "root", 12);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var literal = SnapshotField.Scalar("root", "PPtr<Transform>", "t");
        Assert.Throws<InvalidDataException>(() => link.Encode(writer, literal, _ => 7));
        var reference = SnapshotField.Reference("root", "PPtr<Transform>", "t");
        link.Encode(writer, reference, f => f.GetValue<string>() == "t" ? 7 : throw new InvalidDataException());
        Assert.Equal(12, stream.Length);
    }

    [Fact]
    public void NonFiniteCoordinatesIdentifyTheComponentAndArrayElement()
    {
        var field = new Field("vector", "points", -1, element:
            new Field("Vector3f", "data", 12, members: [new Field("float", "x", 4)]));
        SnapshotField Point(float x) => SnapshotField.Group("data", "Vector3", [SnapshotField.Scalar("x", "float", x)]);
        var values = SnapshotField.Group("points", "vector", [Point(0), Point(float.NaN)], "Vector3");
        using var writer = new BinaryWriter(Stream.Null);
        var error = Assert.Throws<InvalidDataException>(() => field.Encode(writer, values, owner: "Example"));
        Assert.Equal("Non-finite Example.points[1].x.", error.Message);
    }

    [Fact]
    public void OnlyAllowsInfinityForSteppedKeySlopes()
    {
        using var writer = new BinaryWriter(Stream.Null);
        void Write(string name, float value) =>
            new Field("float", name, 4).Encode(writer, SnapshotField.Scalar(name, "float", value));
        Write("outSlope", float.PositiveInfinity);
        Write("inSlope", float.NegativeInfinity);
        Assert.Throws<InvalidDataException>(() => Write("inSlope", float.NaN));
        Assert.Throws<InvalidDataException>(() => Write("time", float.PositiveInfinity));
    }
}
