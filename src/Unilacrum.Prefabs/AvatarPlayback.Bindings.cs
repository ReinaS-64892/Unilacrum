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

    // A curve created or retargeted after import needs the same player binding
    // as a curve read from an .anim or an embedded model clip.
    internal static F NumericTarget(int type, string property, string script = "") =>
        PlayerBinding(type, property, script).Target();

    static Binding PlayerBinding(int type, string property, string script = "")
    {
        if (type == 137 && property.StartsWith("blendShape.", StringComparison.Ordinal))
            return new(type, Hash(property["blendShape.".Length..]), 20);
        if (type is 23 or 25 or 96 or 120 or 137 or 199)
        {
            if (property is "m_SortingOrder" or "m_ReceiveShadows") return new(type, Hash(property), 26);
            if (property.StartsWith("material.", StringComparison.Ordinal))
            {
                // The high nibble distinguishes scalar, vector and color
                // components even when they share the same shader property.
                string name = property["material.".Length..];
                int dot = name.IndexOf('.');
                int channel = dot < 0 ? 8 : dot == name.Length - 2 ? "xyzwrgba".IndexOf(name[^1]) : -1;
                if (channel >= 0)
                    return new(type, (Hash(dot < 0 ? name : name[..dot]) & 0x0fffffff) | (channel << 28), 22);
            }
        }
        // Light curves use a dedicated player binding, except for Behaviour.enabled.
        if (type == 108 && property is "m_Intensity" or "m_BounceIntensity" or "m_Range" or
            "m_Color.r" or "m_Color.g" or "m_Color.b" or "m_Color.a" or "m_ColorTemperature" or
            "m_SpotAngle" or "m_InnerSpotAngle" or "m_CookieSize" or "m_DrawHalo" or
            "m_Shadows.m_Strength" or "m_Shadows.m_Bias" or "m_Shadows.m_NormalBias" or "m_Shadows.m_NearPlane")
            return new(type, Hash(property), 25);
        if (type == 198 && ParticleBindings.Contains(property)) return new(type, Hash(property), 27);
        int constraint = ConstraintKindId(type);
        if (constraint != 0 && ConstraintAttribute(constraint, property) is int attribute)
            return new(type, attribute, constraint);
        return new(type, Hash(property), type == 114 && property == "m_Enabled" ? 24 : 0, script);
    }

    Binding NumericBinding(V curve, string property)
    {
        int type = Int(curve, "classID");
        switch (type)
        {
            case 95 when HumanChannels.TryGetValue(property, out int attribute):
                return new(type, attribute, 8);
            case 95: // Animator float parameter
            case 1 when property == "m_IsActive":
            case 23 or 25 or 96 or 108 or 120 or 137 or 198 or 199:
            case int id when ConstraintKindId(id) != 0:
                return PlayerBinding(type, property);
            case 114 when Script(Field(curve, "script")) is "VRCPhysBone" or "VRCPhysBoneCollider":
                return PlayerBinding(type, property,
                    "VRC.SDK3.Dynamics.PhysBone.Components." + Script(curve["script"]));
            default:
                throw new NotSupportedException($"Unsupported animation property on class {type}.");
        }
    }
}
