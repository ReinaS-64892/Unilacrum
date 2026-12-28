// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using Unilacrum.AssetBundle;

namespace Unilacrum.Prefabs;

// The model supplies the animated local transforms. Its HumanDescription
// supplies a separate T-pose, which can have different rotations and bone roll.
internal sealed partial class FbxHumanMotion
{
    readonly HumanoidRigBuilder.Calibration rig;
    readonly int[] hierarchy, body;
    readonly HashSet<string> required;
    readonly Joint[] joints;
    readonly Limb[] limbs;

    readonly record struct Joint(int Index, int Parent, Vector3 Offset, Quaternion Pre, Quaternion Post, bool Shoulder);
    readonly record struct Limb(int Upper, int Lower, int End, Quaternion BendBasis, Quaternion EndBasis);

    internal static SceneHumanoidAvatar? Avatar(SceneDocument model)
    {
        var root = model.Roots.Single();
        return root.HumanoidAvatar ?? root.CopiedHumanDescription?.CreateAvatar(root.Name + "Avatar");
    }

    internal FbxHumanMotion(SceneDocument model, SceneHumanoidAvatar avatar)
    {
        rig = new(model, avatar);
        var ancestors = new HashSet<int>();
        foreach (int joint in rig.Mapped.Values)
            for (int i = joint; i >= 0 && ancestors.Add(i); i = rig.Parents[i]) { }
        hierarchy = ancestors.Order().ToArray();
        required = hierarchy.Select(i => rig.Nodes[i].Id).ToHashSet();
        body = HumanoidRigBuilder.Body.Select(name => rig.Mapped.GetValueOrDefault(name, -1)).ToArray();

        // Express the axes in the nearest mapped parent's frame so that a
        // helper transform between two mapped bones contributes to the motion.
        Joint Map(int index)
        {
            int parent = rig.Parents[index];
            while (!rig.Axes.ContainsKey(parent)) parent = rig.Parents[parent];
            var axes = rig.Axes[index];
            var pre = Quaternion.Conjugate(rig.Rotations[parent]) * rig.Rotations[rig.Parents[index]] * axes.Pre;
            var delta = rig.World[index].Translation - rig.World[parent].Translation;
            var offset = Vector3.Transform(delta, Quaternion.Conjugate(rig.Rotations[parent]));
            return new(index, parent, offset, Quaternion.Normalize(pre), axes.Post,
                index == body[12] || index == body[13]);
        }
        joints = rig.Mapped.Values.Where(i => i != rig.Mapped["Hips"]).Order().Select(Map).ToArray();
        Limb Chain(string side, string segment, string end)
        {
            int upper = rig.Mapped[side + "Upper" + segment], lower = rig.Mapped[side + "Lower" + segment];
            int tip = rig.Mapped[side + end];
            return new(upper, lower, tip, Quaternion.Conjugate(rig.Axes[upper].Post) * Map(lower).Pre,
                Quaternion.Conjugate(rig.Axes[lower].Post) * Map(tip).Pre);
        }
        limbs = [Chain("Left", "Leg", "Foot"), Chain("Right", "Leg", "Foot"),
            Chain("Left", "Arm", "Hand"), Chain("Right", "Arm", "Hand")];
    }

    internal bool Requires(string id) => required.Contains(id);

    internal SceneHumanMotion Convert(SceneAnimation clip)
    {
        bool Enabled(int part) => clip.Mask == null || clip.Mask.Body[part];
        var tracks = clip.Transforms.ToDictionary(t => t.NodeId);
        var samples = rig.Nodes.Select(n => tracks.GetValueOrDefault(n.Id)?.Samples).ToArray();
        var world = new Matrix4x4[rig.Nodes.Length];
        var rotations = new Quaternion[world.Length];
        var relative = new Quaternion[world.Length];
        var positions = new Vector3[world.Length];
        var orientations = new Quaternion[world.Length];
        var points = new Vector3[body.Length];
        var muscles = new float[MuscleNames.Length];
        var goals = new SceneHumanGoal[Enumerable.Range(9, 4).Any(Enabled) ? limbs.Length : 0];
        var poses = new SceneHumanPose[clip.SampleCount];
        var previous = Quaternion.Identity;
        for (int frame = 0; frame < poses.Length; frame++)
        {
            foreach (int i in hierarchy)
            {
                var rest = rig.Defaults[i];
                var local = samples[i]?[frame] ?? new SceneTransformSample(rest.Position, rest.Rotation, rest.Scale);
                var matrix = Matrix4x4.CreateScale(local.Scale) * Matrix4x4.CreateFromQuaternion(local.Rotation) *
                    Matrix4x4.CreateTranslation(local.Position);
                int parent = rig.Parents[i];
                world[i] = parent < 0 ? matrix : matrix * world[parent];
                rotations[i] = Quaternion.Normalize(parent < 0 ? local.Rotation : rotations[parent] * local.Rotation);
            }
            // The body follows the calibrated bone lengths. Unmapped
            // helpers can change the orientation of the next mapped bone,
            // but cannot add a translation channel to it.
            positions[body[0]] = world[body[0]].Translation;
            orientations[body[0]] = rotations[body[0]];
            foreach (var joint in joints)
            {
                int index = joint.Index;
                var parent = orientations[joint.Parent];
                positions[index] = positions[joint.Parent] + Vector3.Transform(joint.Offset, parent);
                var q = Quaternion.Normalize(Quaternion.Conjugate(parent * joint.Pre) * rotations[index] * joint.Post);
                if (joint.Shoulder)
                {
                    // A clavicle lacks a twist channel. The upper arm
                    // inherits any residual rotation.
                    q = Swing(q);
                    orientations[index] = Quaternion.Normalize(parent * joint.Pre * q * Quaternion.Conjugate(joint.Post));
                }
                else orientations[index] = rotations[index];
                relative[index] = q;
            }
            foreach (var limb in limbs)
            {
                var frameQ = rotations[limb.Upper] * rig.Axes[limb.Upper].Post;
                var target = Vector3.Transform(world[limb.End].Translation - positions[limb.Upper], Quaternion.Conjugate(frameQ));
                var basis = frameQ * Quaternion.Conjugate(relative[limb.Upper]);
                SolveLimb(limb, relative, target);
                var upper = basis * relative[limb.Upper];
                var lower = upper * limb.BendBasis * relative[limb.Lower];
                positions[limb.Lower] = positions[limb.Upper] + Vector3.Transform(Vector3.UnitX * rig.Axes[limb.Upper].Length, upper);
                positions[limb.End] = positions[limb.Lower] + Vector3.Transform(Vector3.UnitX * rig.Axes[limb.Lower].Length, lower);
            }
            for (int i = 0; i < points.Length; i++)
                if (body[i] >= 0) points[i] = positions[body[i]];
            var (center, rotation) = HumanoidRigBuilder.BodyPose(points, rig.Masses);
            if (frame > 0 && Quaternion.Dot(previous, rotation) < 0) rotation = -rotation;
            previous = rotation;
            float height = rig.Center.Y;
            var inverse = Quaternion.Conjugate(rotation);
            for (int i = 0; i < goals.Length; i++)
            {
                if (!Enabled(9 + i))
                {
                    goals[i] = new SceneHumanGoal(Vector3.Zero, Quaternion.Identity);
                    continue;
                }
                var limb = limbs[i];
                int end = limb.End;
                var axes = rig.Axes[end];
                var orientation = rotations[end] * axes.Post;
                var position = world[end].Translation;
                // A foot goal is at the sole, a hand goal at the wrist.
                if (i < 2) position += Vector3.Transform(axes.Length * Vector3.UnitX, orientation);
                var q = Quaternion.Normalize(inverse * orientation);
                if (frame > 0 && Quaternion.Dot(goals[i].Rotation, q) < 0) q = -q;
                goals[i] = new SceneHumanGoal(Vector3.Transform(position - center, inverse) / height, q);
            }
            int offset = 0;
            foreach (var group in Groups)
            {
                if (Enabled(group.Part) && rig.Mapped.TryGetValue(group.Bone, out int index))
                {
                    var angles = Angles(relative[index]);
                    var axes = rig.Axes[index];
                    angles *= axes.Sign;
                    for (int j = 0; j < group.Axes.Length; j++)
                    {
                        int axis = group.Axes[j] - 'x';
                        float angle = angles[axis];
                        float limit = angle < 0 ? -axes.Min[axis] : axes.Max[axis];
                        muscles[offset + j] = limit == 0 ? 0 : angle / limit;
                    }
                }
                offset += group.Axes.Length;
            }
            poses[frame] = new SceneHumanPose(Enabled(0) ? center / height : Vector3.Zero,
                Enabled(0) ? rotation : Quaternion.Identity, muscles, goals);
        }
        return new SceneHumanMotion(MuscleNames, poses);
    }

    // Swing-twist decomposition about the bone's X axis. Each swing coordinate
    // is a tangent of a half-angle, so Euler decomposition gives different
    // results when the joint swings in both directions at once.
    static Quaternion Swing(Quaternion q)
    {
        var twist = new Quaternion(q.X, 0, 0, q.W);
        return twist.LengthSquared() < 1e-12f ? q : q * Quaternion.Conjugate(Quaternion.Normalize(twist));
    }

    static Vector3 Angles(Quaternion q)
    {
        if (q.W < 0) q = -q;
        var swing = Swing(q);
        return 2 * new Vector3(MathF.Atan2(q.X, q.W), MathF.Atan2(swing.Y, swing.W), MathF.Atan2(swing.Z, swing.W));
    }

    // Align two directions by the shortest arc. The bend of a limb that
    // folds completely back on itself is underdetermined.
    static Quaternion Align(Vector3 from, Vector3 to)
    {
        var q = new Quaternion(Vector3.Cross(from, to), MathF.Sqrt(from.LengthSquared() * to.LengthSquared()) + Vector3.Dot(from, to));
        return q.LengthSquared() < 1e-12f ? Quaternion.Identity : Quaternion.Normalize(q);
    }

    void SolveLimb(Limb limb, Quaternion[] rotations, Vector3 target)
    {
        ref var upper = ref rotations[limb.Upper];
        ref var lower = ref rotations[limb.Lower];
        ref var end = ref rotations[limb.End];
        var basis = limb.BendBasis;
        var tip = limb.EndBasis;
        var original = upper * basis * lower;
        var goal = original * tip * end;
        // A knee or elbow can bend only about Z, but can bend past
        // extension. Preserve an already planar bend, including its sign.
        var direction = Vector3.Transform(Vector3.UnitX, lower);
        var twist = Quaternion.Identity;
        if (MathF.Abs(direction.Z) > 1e-6f)
        {
            var arm = Vector3.Transform(direction, basis);
            // Rotate the bend plane towards the wrist/ankle. Its local
            // Z error vanishes both for an extended limb and for a planar
            // bend, so this converges without selecting between two flips
            // at a straight elbow. Bound the work per joint and sample.
            var axis = Vector3.Transform(Vector3.UnitX, Quaternion.Conjugate(basis));
            for (int iteration = 0; iteration < 10 && MathF.Abs(direction.Z) > 1e-6f; iteration++)
            {
                float angle = -MathF.Sign(axis.Y) * direction.Z * .95f;
                twist *= Quaternion.CreateFromAxisAngle(Vector3.UnitX, angle);
                direction = Vector3.Transform(arm, Quaternion.Conjugate(twist * basis));
            }
        }
        var hinge = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.Atan2(direction.Y, direction.X));
        // Compensate any remaining out-of-plane component with a small
        // swing of the chain to preserve the direction to the IK goal.
        var straight = Vector3.UnitX * rig.Axes[limb.Upper].Length;
        var projected = Vector3.Transform(Vector3.UnitX * rig.Axes[limb.Lower].Length, twist * basis * hinge);
        upper = Quaternion.Normalize(upper * Align(straight + projected, target) * twist);

        // The end joint has no twist channel. Preserve its orientation by
        // folding the remaining twist into the lower arm or leg.
        var residual = Quaternion.Conjugate(upper * basis * hinge) * goal;
        var inverse = Quaternion.Conjugate(tip);
        float x = (inverse * residual).X;
        float w = (inverse * new Quaternion(1, 0, 0, 0) * residual).X;
        var transfer = new Quaternion(x, 0, 0, w);
        transfer = transfer.LengthSquared() < 1e-12f ? Quaternion.Identity : Quaternion.Normalize(transfer);
        lower = hinge * transfer;
        end = inverse * Quaternion.Conjugate(transfer) * residual;
    }
}
