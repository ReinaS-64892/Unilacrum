// SPDX-License-Identifier: AGPL-3.0-or-later
namespace Unilacrum.Prefabs;

internal static class ProjectFiles
{
    // Preserve logical project paths for .meta siblings and relative references.
    // Only suppress ancestor cycles. Two mounts of the same assets must still
    // participate in duplicate GUID detection.
    sealed record Folder(string Logical, string Physical, Folder? Parent)
    {
        internal bool Contains(string target)
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            string prefix = Path.EndsInDirectorySeparator(target) ? target : target + Path.DirectorySeparatorChar;
            for (Folder? dir = this; dir != null; dir = dir.Parent)
                if (dir.Physical.Equals(target, comparison) || dir.Physical.StartsWith(prefix, comparison)) return true;
            return false;
        }
    }

    // The project itself or a parent of Assets may also be linked.
    static string PhysicalPath(DirectoryInfo directory)
    {
        if (directory.Parent == null) return directory.FullName;
        return directory.ResolveLinkTarget(true)?.FullName ??
            Path.Combine(PhysicalPath(directory.Parent), directory.Name);
    }

    internal static FileInfo? Target(FileInfo file) =>
        (file.Attributes & FileAttributes.ReparsePoint) == 0 ? file :
        file.ResolveLinkTarget(true) is FileInfo { Exists: true } target ? target : null;

    internal static IEnumerable<string> Enumerate(string root, Func<DirectoryInfo, bool>? descend = null,
        bool ordered = false)
    {
        var start = new DirectoryInfo(root);
        var folders = new Queue<Folder>();
        folders.Enqueue(new(start.FullName, PhysicalPath(start), null));
        while (folders.TryDequeue(out var folder))
        {
            var entries = new DirectoryInfo(folder.Logical).EnumerateFileSystemInfos();
            if (ordered) entries = entries.OrderBy(e => e.Name, StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                if (entry is DirectoryInfo child)
                {
                    if (descend != null && !descend(child)) continue;
                    string physical = Path.Combine(folder.Physical, child.Name);
                    if ((child.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        if (child.ResolveLinkTarget(true) is not DirectoryInfo { Exists: true } target ||
                            folder.Contains(target.FullName)) continue;
                        physical = target.FullName;
                    }
                    folders.Enqueue(new(child.FullName, physical, folder));
                }
                else if (entry is FileInfo file && Target(file) != null) yield return file.FullName;
            }
        }
    }
}
