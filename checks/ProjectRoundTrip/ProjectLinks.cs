// SPDX-License-Identifier: AGPL-3.0-or-later
namespace Unilacrum.ProjectTest;

internal enum LinkMode { Ignore, Preserve, Follow }
internal sealed record TreeEntry(string PhysicalPath, bool Directory, string? LinkTarget = null);

internal sealed record LinkOptions(LinkMode Mode, List<string> AllowedRoots, string Output)
{
    internal static readonly StringComparer Paths = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    static bool Inside(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    static string Expand(string link, string raw)
    {
        if (string.IsNullOrEmpty(raw) || raw.Contains('\0') ||
            (Path.IsPathRooted(raw) && !Path.IsPathFullyQualified(raw))) throw new InvalidDataException();
        // Lexically collapsing "alias/.." could change the destination if alias
        // itself is a symlink. Leading "../" components are unambiguous.
        bool named = false;
        foreach (var part in raw.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (part is "" or ".") continue;
            if (part != "..") named = true;
            else if (named) throw new ArgumentException("Ambiguous link traversal.");
        }
        return Path.GetFullPath(raw, Path.GetDirectoryName(link)!);
    }

    // Relative links stay relative. Rebase absolute project links for portability.
    // External links require a caller-supplied root, including on standalone restore.
    public string Target(string project, string link, string raw)
    {
        var parent = Path.GetDirectoryName(link)!;
        var full = Expand(link, raw);
        if (Inside(project, full))
            return Path.GetRelativePath(parent, full).Replace(Path.DirectorySeparatorChar, '/');
        if (!AllowedRoots.Any(r => Inside(r, full)) || Inside(Output, full))
            throw new UnauthorizedAccessException();
        return full;
    }

    // Check each intermediate link before traversing the next path component.
    // Do not open the logical path after validation: use the resolved physical path.
    public string Resolve(string project, string link)
    {
        string current = link;
        for (int hops = 0; hops < 64; hops++)
        {
            string? root = Inside(project, current) ? project : AllowedRoots.FirstOrDefault(r => Inside(r, current));
            if (root == null || Inside(Output, current) || Inside(current, Output)) throw new UnauthorizedAccessException();
            string path = root;
            var parts = Path.GetRelativePath(root, current).Split(Path.DirectorySeparatorChar);
            bool redirected = false;
            for (int i = 0; i < parts.Length; i++)
            {
                path = Path.Combine(path, parts[i]);
                if (Tree.Excluded(path)) throw new NotSupportedException();
                var next = new FileInfo(path).LinkTarget;
                if (next == null) continue;
                current = Expand(path, next);
                for (int j = i + 1; j < parts.Length; j++) current = Path.Combine(current, parts[j]);
                redirected = true;
                break;
            }
            if (!redirected) return current;
        }
        throw new InvalidDataException("Too many link hops.");
    }
}
