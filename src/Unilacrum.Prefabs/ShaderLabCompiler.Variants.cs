// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.RegularExpressions;

namespace Unilacrum.Prefabs;

internal sealed partial class ShaderLabCompiler
{
    static readonly string[] Builtins = ["STEREO_INSTANCING_ON", "UNITY_SINGLE_PASS_STEREO",
        "DIRECTIONAL", "VERTEXLIGHT_ON", "SHADOWS_DEPTH", "SHADOWS_CUBE", "SHADOWS_SCREEN",
        "POINT", "SPOT", "POINT_COOKIE", "DIRECTIONAL_COOKIE"];

    sealed record Choice(bool Local, string[] Names);
    static IEnumerable<Choice> Choices(string code, string[] skipped)
    {
        // Bound the cross product before multiplying by lights and stereo.
        // Larger declarations stay specialized on the material's saved state.
        int budget = 4;
        var used = new HashSet<string>(Builtins, StringComparer.Ordinal);
        foreach (Match match in FeatureDirective.Matches(code))
        {
            if (match.Groups["kind"].Value == "dynamic_branch") continue;
            var names = match.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(k => k.All(c => c == '_') ? "" : k).Distinct().ToArray();
            if (names.Length == 1 && names[0] != "" && match.Groups["kind"].Value == "shader_feature") names = ["", names[0]];
            if (names.Length < 2) continue;
            // Unity removes stripped alternatives before forming the cross product.
            // An empty group contributes no keyword and consumes no variant budget.
            names = names.Except(skipped).ToArray();
            if (names.Length == 0 || names.Length > budget ||
                names.Any(n => n != "" && (used.Contains(n) || !Regex.IsMatch(n, @"^[a-zA-Z_]\w*$")))) continue;
            used.UnionWith(names);
            budget /= names.Length;
            yield return new(match.Groups["local"].Success, names);
        }
    }

    static IEnumerable<string> Dynamic(Pass pass) =>
        (pass.Groups ?? []).SelectMany(g => g.Names).Where(n => n != "");

    static IEnumerable<string[]> Lights(Pass pass)
    {
        if (pass.Mode == "ShadowCaster")
        {
            yield return ["SHADOWS_DEPTH"];
            yield return ["SHADOWS_CUBE"];
            yield break;
        }
        if (pass.Mode == "ForwardAdd")
        {
            foreach (string light in new[] { "DIRECTIONAL", "POINT", "SPOT", "POINT_COOKIE", "DIRECTIONAL_COOKIE" })
            {
                yield return [light];
                if (pass.Shadows && light != "DIRECTIONAL_COOKIE")
                    yield return [light, light switch {
                        "SPOT" => "SHADOWS_DEPTH", "DIRECTIONAL" => "SHADOWS_SCREEN", _ => "SHADOWS_CUBE"
                    }];
            }
            yield break;
        }
        if (pass.Mode != "ForwardBase") { yield return []; yield break; }
        yield return ["DIRECTIONAL"];
        if (pass.VertexLights) yield return ["DIRECTIONAL", "VERTEXLIGHT_ON"];
        if (!pass.Shadows) yield break;
        yield return ["DIRECTIONAL", "SHADOWS_SCREEN"];
        if (pass.VertexLights) yield return ["DIRECTIONAL", "VERTEXLIGHT_ON", "SHADOWS_SCREEN"];
    }

    // At most 9 light states x 4 feature combinations x 3 stereo modes.
    static IEnumerable<int[]> Options(Pass pass, string[] keywords)
    {
        IEnumerable<string[]> sets = Lights(pass);
        foreach (var group in pass.Groups ?? [])
            sets = sets.SelectMany(set => group.Names.Select(name => name == "" ? set : set.Append(name).ToArray()));
        foreach (var set in sets)
        {
            if (pass.Skip != null && set.Any(pass.Skip.Contains)) continue;
            int[] keys = set.Select(k => Array.IndexOf(keywords, k)).Order().ToArray();
            yield return keys;
            if (pass.Skip?.Contains(Builtins[0]) != true) yield return [0, .. keys];
            if (pass.Skip?.Contains(Builtins[1]) != true) yield return [1, .. keys];
        }
    }

    static string[] Skipped(string code) =>
        Regex.Matches(code, @"(?m)^[ \t]*#\s*pragma[ \t]+skip_variants[ \t]+([^\r\n]+)")
            .SelectMany(m => m.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToArray();
}
