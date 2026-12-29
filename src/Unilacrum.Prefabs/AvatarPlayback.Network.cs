// SPDX-License-Identifier: AGPL-3.0-or-later
namespace Unilacrum.Prefabs;

internal sealed partial class AvatarPlayback
{
    // SDK network IDs follow the Editor's word order, including case and
    // punctuation, with hierarchy order breaking ties between identical paths.
    // ICU's ordering of '/', '_' and '-' differs from the Editor's. Map the
    // ASCII primary weights explicitly to make builds independent of locale.
    static string OwnerWord(string path)
    {
        const string punctuation = " !\"#$%&()*,./:;?@[\\]^_`{|}~+<=>";
        var word = new char[path.Length];
        int count = 0;
        foreach (char c in path)
        {
            if (c is '-' or '\'') continue;
            int ordinal = punctuation.IndexOf(c);
            word[count++] = ordinal >= 0 ? (char)(1 + ordinal) : char.ToLowerInvariant(c);
        }
        return new string(word, 0, count);
    }

    internal static IEnumerable<T> OrderNetworkOwners<T>(IEnumerable<T> owners, Func<T, string> relativePath) =>
        owners.Select(owner => (owner, path: relativePath(owner)))
            .OrderBy(pair => OwnerWord(pair.path), StringComparer.Ordinal)
            .ThenBy(pair => pair.path.Length)
            .ThenBy(pair => pair.path, StringComparer.InvariantCulture)
            .Select(pair => pair.owner);
}
