// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;

namespace Unilacrum.Prefabs;

internal static class FbxNodeNames
{
    // Resolve collisions in FBX connection order, before sorting the hierarchy.
    internal static Dictionary<T, string> Resolve<T>(T root, Func<T, string> name,
        Func<T, IEnumerable<T>> children, bool legacy) where T : notnull
    {
        var names = new Dictionary<T, string>();
        var pending = new Stack<T>();
        pending.Push(root);
        var used = new HashSet<string>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        if (legacy) counts[""] = 1;
        while (pending.TryPop(out var parent))
        {
            var group = children(parent).ToArray();
            for (int i = group.Length - 1; i >= 0; i--) pending.Push(group[i]);
            if (legacy)
            {
                if (EqualityComparer<T>.Default.Equals(parent, root)) continue;
                // Legacy numbering is global and follows the original hierarchy.
                string label = name(parent);
                int occurrence = counts.GetValueOrDefault(label);
                counts[label] = occurrence + 1;
                if (occurrence > 0) label += " " + occurrence.ToString(CultureInfo.InvariantCulture);
                while (!used.Add(label)) label += " 1";
                names[parent] = label;
                continue;
            }

            used.Clear();
            counts.Clear();
            foreach (var child in group)
            {
                string label = name(child);
                if (label.Length == 0) label = " ";
                if (used.Add(label)) names.Add(child, label);
            }
            // Existing numbered siblings reserve their names. The last duplicate
            // gets the lowest available suffix.
            for (int i = group.Length - 1; i >= 0; i--)
            {
                var child = group[i];
                if (names.ContainsKey(child)) continue;
                string label = name(child);
                if (label.Length == 0) label = " ";
                int suffix = counts.GetValueOrDefault(label);
                string candidate;
                do candidate = label + " " + (++suffix).ToString(CultureInfo.InvariantCulture);
                while (!used.Add(candidate));
                counts[label] = suffix;
                names.Add(child, candidate);
            }
        }
        return names;
    }

    // The first model using a shared mesh supplies its name before hierarchy sorting.
    internal static Dictionary<int, string> MeshNames<T>(T root, Func<T, IEnumerable<T>> children,
        Func<T, int> mesh, Func<T, string> name)
    {
        var names = new Dictionary<int, string>();
        var pending = new Stack<T>();
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            int index = mesh(node);
            if (index >= 0) names.TryAdd(index, name(node));
            foreach (var child in children(node).Reverse()) pending.Push(child);
        }
        return names;
    }

    internal static readonly IComparer<string> Order = Comparer<string>.Create(Compare);

    private static int Compare(string a, string b)
    {
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
            {
                int startA = i, startB = j;
                while (i < a.Length && char.IsAsciiDigit(a[i])) i++;
                while (j < b.Length && char.IsAsciiDigit(b[j])) j++;
                var x = a.AsSpan(startA, i - startA).TrimStart('0');
                var y = b.AsSpan(startB, j - startB).TrimStart('0');
                int c = x.Length.CompareTo(y.Length);
                if (c == 0) c = x.SequenceCompareTo(y);
                if (c == 0) c = (j - startB).CompareTo(i - startA);
                if (c != 0) return c;
                continue;
            }
            int diff = char.ToLowerInvariant(a[i++]).CompareTo(char.ToLowerInvariant(b[j++]));
            if (diff != 0) return diff;
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }
}
