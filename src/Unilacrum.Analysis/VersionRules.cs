// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.RegularExpressions;
using Semver;

namespace Unilacrum.Analysis;

internal static class VersionRules
{
    public static SemVersion? Package(string? raw) =>
        SemVersion.TryParse(raw, SemVersionStyles.Strict, out var v) ? v : null;

    // Map Unity's release channels to ordered numeric identifiers. This representation
    // is used only for comparisons between editor versions, never for package versions.
    public static SemVersion? Editor(string raw)
    {
        var m = Regex.Match(raw, @"^(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:([abfcpx])(\d*))?(?:-.*)?$");
        if (!m.Success) return null;
        string Number(int i) => m.Groups[i].Length == 0 ? "0" : m.Groups[i].Value;
        int channel = m.Groups[4].Value switch { "a" => 1, "b" => 2, "f" or "c" => 3, "p" => 4, "x" => 5, _ => 0 };
        return Package($"{Number(1)}.{Number(2)}.{Number(3)}-{channel}.{Number(5)}");
    }

    // null denotes an invalid expression. A bare version is an inclusive minimum.
    public static bool? Matches(SemVersion actual, string expression, bool editor)
    {
        SemVersion? Parse(string s) => editor ? Editor(s) :
            SemVersion.TryParse(s, SemVersionStyles.OptionalMinorPatch, out var v) ? v : null;
        if (expression.Length == 0) return true;
        if (expression[0] is not ('[' or '('))
            return Parse(expression) is { } min ? actual.ComparePrecedenceTo(min) >= 0 : null;
        if (expression.Length < 3 || expression[^1] is not (']' or ')')) return null;
        var parts = expression[1..^1].Split(',');
        if (parts.Length == 1 && expression[0] == '[' && expression[^1] == ']' && Parse(parts[0]) is { } exact)
            return actual.ComparePrecedenceTo(exact) == 0;
        if (parts.Length != 2 || parts.All(string.IsNullOrEmpty)) return null;
        var lower = Parse(parts[0]);
        var upper = Parse(parts[1]);
        if ((lower == null && parts[0] != "") || (upper == null && parts[1] != "") ||
            (lower != null && upper != null && lower.ComparePrecedenceTo(upper) > 0)) return null;
        return (lower == null || actual.ComparePrecedenceTo(lower) >= (expression[0] == '[' ? 0 : 1)) &&
               (upper == null || actual.ComparePrecedenceTo(upper) <= (expression[^1] == ']' ? 0 : -1));
    }
}
