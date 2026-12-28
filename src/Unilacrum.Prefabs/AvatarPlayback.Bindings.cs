// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Hashing;
using System.Text;
using F = Unilacrum.SnapshotField;
using V = Unilacrum.ComponentValue;

namespace Unilacrum.Prefabs;

internal sealed partial class AvatarPlayback
{
    // The editor can leave genericBindings empty on a perfectly valid .anim.
    // Generate the Animator property order independently of that optional cache.
    static readonly Dictionary<string, int> HumanChannels = HumanBindings()
        .Select((name, index) => (name, index)).ToDictionary(p => p.name, p => p.index, StringComparer.Ordinal);

    static IEnumerable<string> HumanBindings()
    {
        foreach (string part in new[] { "Motion", "Root", "LeftFoot", "RightFoot", "LeftHand", "RightHand" })
            foreach (string suffix in new[] { "T.x", "T.y", "T.z", "Q.x", "Q.y", "Q.z", "Q.w" })
                yield return part + suffix;

        foreach (string name in FbxHumanMotion.MuscleNames)
            yield return SceneHumanMotion.MuscleBinding(name);

        foreach (string bone in new[] { "Spine", "Chest", "UpperChest", "Neck", "Head",
            "LeftUpperLeg", "LeftLowerLeg", "LeftFoot", "LeftToes", "RightUpperLeg", "RightLowerLeg",
            "RightFoot", "RightToes", "LeftShoulder", "LeftUpperArm", "LeftLowerArm", "LeftHand",
            "RightShoulder", "RightUpperArm", "RightLowerArm", "RightHand" })
            foreach (char axis in "xyz") yield return bone + "TDOF." + axis;
    }

    readonly record struct Binding(int Class, int Attribute, int Custom, string Script = "")
    {
        internal F Target() => F.Group("target", "Property", [
            Number("class", Class), Number("attribute", Attribute), Number("custom", Custom), Text("script", Script)]);
    }

    static int Hash(string name) => unchecked((int)Crc32.HashToUInt32(Encoding.UTF8.GetBytes(name)));

    Binding NumericBinding(V curve, string property)
    {
        int type = Int(curve, "classID");
        switch (type)
        {
            case 95 when HumanChannels.TryGetValue(property, out int attribute):
                return new(type, attribute, 8);
            case 95: // Animator float parameter
            case 1 when property == "m_IsActive":
            case 137 when property == "m_Enabled":
                return new(type, Hash(property), 0);
            case 137 when property.StartsWith("blendShape.", StringComparison.Ordinal):
                return new(type, Hash(property["blendShape.".Length..]), 20);
            case 114 when Script(Field(curve, "script")) is "VRCPhysBone" or "VRCPhysBoneCollider":
                return new(type, Hash(property), property == "m_Enabled" ? 24 : 0,
                    "VRC.SDK3.Dynamics.PhysBone.Components." + Script(curve["script"]));
            default:
                throw new NotSupportedException($"Unsupported animation property on class {type}.");
        }
    }
}
