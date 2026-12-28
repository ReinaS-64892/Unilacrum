// SPDX-License-Identifier: AGPL-3.0-or-later
namespace Unilacrum.Prefabs;

internal sealed partial class FbxHumanMotion
{
    // HumanTrait order. Each joint uses a subset of its local swing (Z, Y)
    // and twist (X) axes. Part is the AvatarMask body bit for that muscle.
    internal sealed record MuscleGroup(string Bone, int Part, string Axes, params string[] Names);

    internal static readonly MuscleGroup[] Groups = MuscleGroups().ToArray();
    internal static readonly string[] MuscleNames = Groups.SelectMany(g => g.Names).ToArray();

    static IEnumerable<MuscleGroup> MuscleGroups()
    {
        foreach (string part in new[] { "Spine", "Chest", "UpperChest" })
            yield return new(part, 1, "zyx", part + " Front-Back", part + " Left-Right", part + " Twist Left-Right");
        foreach (string part in new[] { "Neck", "Head" })
            yield return new(part, 2, "zyx", part + " Nod Down-Up", part + " Tilt Left-Right", part + " Turn Left-Right");
        (string, int)[] sides = [("Left", 0), ("Right", 1)];
        foreach (var (side, _) in sides)
            yield return new(side + "Eye", 2, "zy", side + " Eye Down-Up", side + " Eye In-Out");
        yield return new("Jaw", 2, "zy", "Jaw Close", "Jaw Left-Right");
        foreach (var (side, index) in sides)
        {
            int part = 3 + index;
            yield return new(side + "UpperLeg", part, "zyx", side + " Upper Leg Front-Back",
                side + " Upper Leg In-Out", side + " Upper Leg Twist In-Out");
            yield return new(side + "LowerLeg", part, "zx", side + " Lower Leg Stretch", side + " Lower Leg Twist In-Out");
            yield return new(side + "Foot", part, "zy", side + " Foot Up-Down", side + " Foot Twist In-Out");
            yield return new(side + "Toes", part, "z", side + " Toes Up-Down");
        }
        foreach (var (side, index) in sides)
        {
            int part = 5 + index;
            yield return new(side + "Shoulder", part, "zy", side + " Shoulder Down-Up", side + " Shoulder Front-Back");
            yield return new(side + "UpperArm", part, "zyx", side + " Arm Down-Up", side + " Arm Front-Back", side + " Arm Twist In-Out");
            yield return new(side + "LowerArm", part, "zx", side + " Forearm Stretch", side + " Forearm Twist In-Out");
            yield return new(side + "Hand", part, "zy", side + " Hand Down-Up", side + " Hand In-Out");
        }
        foreach (var (side, index) in sides)
            foreach (string finger in new[] { "Thumb", "Index", "Middle", "Ring", "Little" })
            {
                string prefix = side + " " + finger;
                yield return new(side + finger + "Proximal", 7 + index, "zy", prefix + " 1 Stretched", prefix + " Spread");
                yield return new(side + finger + "Intermediate", 7 + index, "z", prefix + " 2 Stretched");
                yield return new(side + finger + "Distal", 7 + index, "z", prefix + " 3 Stretched");
            }
    }
}
