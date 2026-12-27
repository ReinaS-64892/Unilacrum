// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum;
using Unilacrum.AssetBundle;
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

    [Fact]
    public void HiddenScaleConstraintRequiresTwoMatchingWeightsAndOneSource()
    {
        void Encode(float global, float weight, int count = 1, string type = "VRCScaleConstraint")
        {
            ObjectSnapshot Component(IEnumerable<SnapshotField> fields) => new("AvatarComponent.0", type, fields,
                "VRC.SDK3.Dynamics.Constraint.Components", "VRC.SDK3.Dynamics.Constraint.dll");
            var layout = ComponentLayout.For(Component([]));
            SnapshotField Data(Field field, string parent = "")
            {
                string name = field.Name;
                if (field.Element != null) return SnapshotField.Group(name, field.Source, [], field.Element.Source);
                if (field.Members.Length > 0)
                    return SnapshotField.Group(name, field.Source, field.Members.Select(f => Data(f, name)));
                if (field.Type.StartsWith("PPtr<")) return SnapshotField.Reference(name, field.Source, "");
                object value = field.Source switch
                {
                    "int" => (long)count, "bool" => true,
                    "float" => name == "GlobalWeight" ? global : name == "Weight" && parent == "source0" ? weight : 0f,
                    _ => throw new InvalidOperationException(name)
                };
                return SnapshotField.Scalar(name, field.Source, value);
            }
            var snapshot = Component(layout.Fields.Select(f => Data(f)).Prepend(SnapshotField.Scalar("m_Enabled", "bool", true)));
            using var writer = new BinaryWriter(Stream.Null);
            layout.Encode(writer, snapshot, _ => default);
        }
        Encode(.5f, 1);
        Encode(float.NaN, float.NaN);
        Assert.Throws<InvalidDataException>(() => Encode(float.NaN, 1));
        Assert.Throws<InvalidDataException>(() => Encode(1, float.NaN));
        Assert.Throws<InvalidDataException>(() => Encode(float.NaN, float.NaN, 2));
        Assert.Throws<InvalidDataException>(() => Encode(float.NaN, float.NaN, type: "VRCPositionConstraint"));
        Assert.Throws<InvalidDataException>(() => Encode(float.PositiveInfinity, float.PositiveInfinity));
    }
}
