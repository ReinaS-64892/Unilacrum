// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;

namespace Unilacrum.Prefabs;

internal sealed partial class AvatarPlayback
{
    // The player reserves negative attributes for constraint-wide settings.
    // Indexed source properties use four low bits for the field within a row.
    static int ConstraintKindId(int type) => type switch
    {
        1818360608 => 31, 1818360609 => 32, 1818360610 => 33,
        895512359 => 34, 1773428102 => 35, 1183024399 => 36,
        _ => 0
    };

    static int? ConstraintAttribute(int kind, string property)
    {
        int? field = (kind, property) switch
        {
            (31 or 32 or 33, "m_Active") => -6,
            (34, "m_Active") => -12,
            (35, "m_Active") => -9,
            (36, "m_Active") => -15,
            (36, "m_Roll") => -11,
            (31 or 32 or 33, "m_Weight") => -13,
            (_, "m_Weight") => -16,
            _ => null
        };
        if (field.HasValue || property.Length == 0) return field;
        int axis = "XYZ".IndexOf(property[^1]);
        if (axis >= 0)
            return (kind, property[..^1]) switch
            {
                (31, "m_AffectTranslation") or (32, "m_AffectRotation") or (33, "m_AffectScaling") => -9 + axis,
                (34, "m_AffectRotation") or (35, "m_AffectTranslation") => -15 + axis,
                (35, "m_AffectRotation") => -12 + axis,
                _ => null
            };

        int row = property.IndexOf(".Array.data[", StringComparison.Ordinal);
        axis = "xyz".IndexOf(property[^1]);
        if (row < 0)
            return axis < 0 ? null : (kind, property[..^1]) switch
            {
                (31, "m_TranslationOffset.") or (32, "m_RotationOffset.") => -12 + axis,
                (33, "m_ScaleAtRest.") => -16 + axis,
                _ => null
            };

        int start = row + ".Array.data[".Length;
        int end = property.IndexOf(']', start);
        if (end < 0 || !int.TryParse(property.AsSpan(start, end - start), NumberStyles.None,
                CultureInfo.InvariantCulture, out int index) || index > int.MaxValue / 16) return null;
        string suffix = property[(end + 1)..];
        int offset = index * 16;
        if (property[..row] == "m_Sources" && suffix == ".weight")
            return offset + (kind switch { 34 => 7, 35 => 15, 36 => 4, _ => 12 });
        if (kind != 35 || suffix.Length != 2 || suffix[0] != '.' || axis < 0) return null;
        return property[..row] switch
        {
            "m_TranslationOffsets" => offset + 8 + axis,
            "m_RotationOffsets" => offset + 11 + axis,
            _ => null
        };
    }
}
