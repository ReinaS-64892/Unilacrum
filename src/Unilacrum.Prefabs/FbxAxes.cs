// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;

namespace Unilacrum.Prefabs;

/// <summary>FBX axis conversion after the local X reflection shared by all nodes.</summary>
internal readonly struct FbxAxes
{
    private readonly Matrix4x4 position;
    private readonly Quaternion rotation;
    private readonly float determinant;
    public bool ReversesWinding => Bake && determinant < 0;
    public bool Bake { get; }

    // Signed, one-based axes. The FBX front axis points opposite the viewing direction.
    public FbxAxes(double right, double up, double front, bool bake)
    {
        static Vector3 Axis(double code) => code switch
        {
            1 => Vector3.UnitX, -1 => -Vector3.UnitX,
            2 => Vector3.UnitY, -2 => -Vector3.UnitY,
            3 => Vector3.UnitZ, -3 => -Vector3.UnitZ,
            _ => throw new NotSupportedException("Invalid FBX coordinate axis.")
        };

        var x = -Axis(right);
        var y = Axis(up);
        var z = Axis(front);
        position = new Matrix4x4(-x.X, -y.X, -z.X, 0,
                                 x.Y,  y.Y,  z.Y, 0,
                                 x.Z,  y.Z,  z.Z, 0,
                                   0,    0,    0, 1);
        Bake = bake;
        // Baking expresses every local space in Unity axes, without the root compensation.
        if (Bake) position *= Matrix4x4.CreateScale(-1, 1, -1);
        determinant = position.GetDeterminant();
        if (determinant == 0) throw new NotSupportedException("FBX coordinate axes must be distinct.");
        // A reflected basis still needs a proper rotation. Unity preserves local scale.
        var basis = determinant < 0 ? Matrix4x4.CreateScale(-1) * position : position;
        rotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(basis));
    }

    public Vector3 Direction(Vector3 value) => Vector3.TransformNormal(value, position);

    public void Transform(bool topLevel, ref Vector3 translation, ref Quaternion orientation, ref Vector3 scale)
    {
        if (Bake)
        {
            translation = Direction(translation);
            var xyz = new Vector3(orientation.X, orientation.Y, orientation.Z);
            orientation = new Quaternion(Direction(xyz) * determinant, orientation.W);
            scale = Direction(scale) * Direction(Vector3.One);
        }
        else if (topLevel)
        {
            translation = Direction(translation);
            orientation = rotation * orientation;
        }
    }

    public Matrix4x4 BindPose(Matrix4x4 pose) =>
        Bake ? Matrix4x4.Transpose(position) * pose * position : pose;

    public void BakeMesh(IList<Vector3> vertices, IList<Vector3>? normals, IList<Vector4>? tangents,
        IList<int> indices, bool defaultTangents)
    {
        for (int i = 0; i < vertices.Count; i++)
        {
            vertices[i] = Direction(vertices[i]);
            if (normals != null) normals[i] = Direction(normals[i]);
            if (tangents == null) continue;
            var t = tangents[i];
            tangents[i] = defaultTangents ? new Vector4(1, 0, 0, -1) :
                new Vector4(Direction(new Vector3(t.X, t.Y, t.Z)), t.W * determinant);
        }
        if (determinant < 0)
            for (int i = 0; i < indices.Count; i += 3)
                (indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
    }
}
