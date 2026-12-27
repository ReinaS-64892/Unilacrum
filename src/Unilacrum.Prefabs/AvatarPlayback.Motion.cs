// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using F = Unilacrum.SnapshotField;
using V = Unilacrum.ComponentValue;

namespace Unilacrum.Prefabs;

internal sealed partial class AvatarPlayback
{
    // Root and IK goals each use a position and a quaternion. The relative
    // poses are the start pose expressed in the last frame's coordinates.
    static F MotionSettings(Dictionary<int, (float First, float Last)> tracks, bool human, float duration, V settings)
    {
        bool Has(int index) => tracks.Keys.Any(i => i >= index && i < index + 7);
        (Vector3 T, Quaternion Q) Pose(int index, bool end = false)
        {
            float Value(int offset, float fallback = 0) => tracks.TryGetValue(index + offset, out var sample)
                ? end ? sample.Last : sample.First : fallback;
            var q = new Quaternion(Value(3), Value(4), Value(5), Value(6, 1));
            return (new(Value(0), Value(1), Value(2)), q.LengthSquared() == 0 ? Quaternion.Identity : Quaternion.Normalize(q));
        }
        F Transform(string name, (Vector3 T, Quaternion Q) pose) => Items(name, "float",
            new[] { pose.T.X, pose.T.Y, pose.T.Z, pose.Q.X, pose.Q.Y, pose.Q.Z, pose.Q.W }.Select(v => Float("data", v)));
        F Delta(string name, int index)
        {
            var first = Pose(index);
            var last = Pose(index, true);
            var inverse = Quaternion.Conjugate(last.Q);
            return Transform(name, (Vector3.Transform(first.T - last.T, inverse), inverse * first.Q));
        }

        int origin = Has(0) ? 0 : 7;
        var a = Pose(origin);
        var b = Pose(origin, true);
        var speed = Vector3.Zero;
        float angular = 0;
        if (duration > 0)
        {
            speed = Vector3.Transform(b.T - a.T, Quaternion.Conjugate(a.Q)) / duration;
            var turn = Quaternion.Conjugate(a.Q) * b.Q;
            angular = MathF.Atan2(2 * (turn.W * turn.Y + turn.X * turn.Z), 1 - 2 * (turn.Y * turn.Y + turn.X * turn.X)) / duration;
            if (Bool(settings, "m_LoopBlendPositionXZ")) speed.X = speed.Z = 0;
            if (Bool(settings, "m_LoopBlendPositionY")) speed.Y = 0;
            if (Bool(settings, "m_LoopBlendOrientation")) angular = 0;
        }
        var fields = new List<F> {
            Items("m_AverageSpeed", "float", new[] { speed.X, speed.Y, speed.Z }.Select(v => Float("data", v))),
            Float("m_AverageAngularSpeed", angular)
        };
        if (Has(7))
        {
            fields.Add(Transform("m_StartX", Pose(7)));
            fields.Add(Transform("m_StopX", Pose(7, true)));
            if (human) fields.Add(Delta("m_RootX", 7));
        }
        if (Has(14)) fields.Add(Transform("m_LeftFootStartX", Pose(14)));
        if (Has(21)) fields.Add(Transform("m_RightFootStartX", Pose(21)));
        for (int goal = 0; goal < 4; goal++)
            if (Has(14 + 7 * goal)) fields.Add(Delta($"m_GoalArray[{goal}]", 14 + 7 * goal));
        return F.Group("motionSettings", "Motion", fields);
    }
}
