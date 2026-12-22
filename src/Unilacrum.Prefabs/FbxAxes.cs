using System.Numerics;

namespace Unilacrum.Prefabs;

/// <summary>Top-level FBX conversion after the local X reflection shared by all nodes.</summary>
internal readonly struct FbxAxes
{
    private readonly Matrix4x4 position;
    public Quaternion Rotation { get; }

    // Signed, one-based axes. The FBX front axis points opposite the viewing direction.
    public FbxAxes(double right, double up, double front)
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
        float determinant = position.GetDeterminant();
        if (determinant == 0) throw new NotSupportedException("FBX coordinate axes must be distinct.");
        // A reflected basis still needs a proper rotation. Unity preserves local scale.
        var basis = determinant < 0 ? Matrix4x4.CreateScale(-1) * position : position;
        Rotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(basis));
    }

    public Vector3 Position(Vector3 mirrored) => Vector3.Transform(mirrored, position);
}
