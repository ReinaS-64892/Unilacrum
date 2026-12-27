// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using System.Security.Cryptography;
using Google.Protobuf;
using Unilacrum.ProjectTest.Wire;
using Unilacrum.Yaml;
using Mode = Unilacrum.ProjectTest.Wire.FileEntry.Types.Encoding;

namespace Unilacrum.ProjectTest;

internal static class ProjectPackage
{
    private static string Payload(int index) => $"files/{index:D8}";

    public static ProjectManifest Pack(string source, string package, Report report)
    {
        var manifest = new ProjectManifest { Major = 1 };
        using var zip = new ZipArchive(File.Open(package, FileMode.CreateNew, FileAccess.Write), ZipArchiveMode.Create);
        foreach (var (path, item) in Tree.Inventory(source, report, countLinks: true))
        {
            report.Id(path);
            var entry = new FileEntry { Path = path };
            int index = manifest.Entries.Count;
            manifest.Entries.Add(entry);
            if (item.LinkTarget is string target)
            {
                entry.Encoding = Mode.Symlink;
                entry.LinkTarget = target;
                entry.DirectoryLink = item.Directory;
                continue;
            }
            if (item.Directory) continue;
            using var file = File.OpenRead(item.PhysicalPath);
            using var buffer = new MemoryStream();
            Stream payload = file;
            entry.Encoding = Mode.Opaque;
            if (Tree.Detect(path, file) == ProjectFormat.Yaml)
            {
                var stage = "parse";
                try
                {
                    var yaml = Tree.ReadYaml(path, file);
                    stage = "encode";
                    if (report.CheckModel && Path.GetExtension(path).ToLowerInvariant() is ".unity" or ".prefab")
                    {
                        stage = "model-import";
                        ModelArchive.Encode(yaml, report).WriteTo(buffer);
                        entry.Encoding = Mode.SceneModel;
                    }
                    else
                    {
                        var message = YamlProtobuf.ToMessage(yaml, includeSource: false);
                        stage = "render";
                        YamlProtobuf.FromMessage(message);
                        message.WriteTo(buffer);
                        entry.Encoding = Mode.YamlTree;
                        report.GenericDocuments += message.Documents.Count;
                    }
                    buffer.Position = 0;
                    payload = buffer;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    report.Error(stage, path, ex);
                    if (report.CheckModel)
                    {
                        entry.Encoding = Mode.Unavailable;
                        continue;
                    }
                    entry.Encoding = Mode.Fallback;
                    file.Position = 0;
                }
            }
            using var destination = zip.CreateEntry(Payload(index)).Open();
            entry.Size = payload.Length;
            entry.Sha256 = Copy(payload, destination, entry.Size);
        }
        using var output = zip.CreateEntry("project.pb").Open();
        manifest.WriteTo(output);
        return manifest;
    }

    private static ByteString Copy(Stream input, Stream output, long size)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[65536];
        int count;
        while ((count = input.Read(buffer)) > 0)
        {
            size -= count;
            if (size < 0) throw new InvalidDataException();
            hash.AppendData(buffer, 0, count);
            output.Write(buffer, 0, count);
        }
        if (size != 0) throw new InvalidDataException();
        return ByteString.CopyFrom(hash.GetHashAndReset());
    }

    // This stage has no access to the source directory.
    public static void Restore(string package, string destination, Report report)
    {
        using var zip = ZipFile.OpenRead(package);
        var manifestEntry = zip.GetEntry("project.pb") ?? throw new InvalidDataException();
        if (manifestEntry.Length > 64 * 1024 * 1024) throw new InvalidDataException();
        using var input = manifestEntry.Open();
        var manifest = ProjectManifest.Parser.ParseFrom(input);
        if (manifest.Major != 1) throw new NotSupportedException();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var links = new List<(FileEntry Entry, string Target)>();
        foreach (var entry in manifest.Entries)
        {
            var parts = entry.Path.Split('/');
            if (!Tree.Roots.Contains(parts[0]) || parts.Any(p => p is "" or "." or ".." ||
                p.Contains('\\') || p.Contains(':') || p.Contains('\0')) || !paths.Add(entry.Path) ||
                (entry.Encoding != Mode.Directory && Tree.Excluded(entry.Path)) ||
                (parts.Length == 1 && entry.Encoding is not (Mode.Directory or Mode.Symlink)))
                throw new InvalidDataException();
            // An entry can never be written through a link or under a file.
            if (parts.Length > 1 && !directories.Contains(entry.Path[..entry.Path.LastIndexOf('/')]))
                throw new InvalidDataException();
            if (entry.Encoding == Mode.Directory) directories.Add(entry.Path);
            if (entry.Encoding == Mode.Symlink)
            {
                var target = report.Links.Target(destination, Path.Combine(destination, entry.Path), entry.LinkTarget);
                links.Add((entry, target));
            }
        }
        if (Path.Exists(destination)) throw new IOException();
        Directory.CreateDirectory(destination);
        for (int i = 0; i < manifest.Entries.Count; i++)
        {
            var entry = manifest.Entries[i];
            if (entry.Encoding == Mode.Symlink) continue;
            if (entry.Encoding == Mode.Unavailable)
            {
                if (!report.CheckModel) report.Issue("restore", "Unavailable", entry.Path, "未格納の文書", true);
                continue;
            }
            var target = Path.Combine(destination, entry.Path);
            if (entry.Encoding == Mode.Directory) { Directory.CreateDirectory(target); continue; }
            try
            {
                var item = zip.GetEntry(Payload(i)) ?? throw new InvalidDataException();
                if (item.Length != entry.Size) throw new InvalidDataException();
                using var stream = item.Open();
                using var file = File.Open(target, FileMode.CreateNew, FileAccess.Write);
                switch (entry.Encoding)
                {
                    case Mode.SceneModel:
                    case Mode.YamlTree:
                        using (var buffer = new MemoryStream())
                        {
                            if (Copy(stream, buffer, entry.Size) != entry.Sha256) throw new InvalidDataException();
                            buffer.Position = 0;
                            if (entry.Encoding == Mode.SceneModel)
                                ModelArchive.Decode(buffer, file, Path.GetExtension(entry.Path).ToLowerInvariant());
                            else YamlProtobuf.Decode(buffer, file);
                        }
                        break;
                    case Mode.Opaque:
                    case Mode.Fallback:
                        if (Copy(stream, file, entry.Size) != entry.Sha256) throw new InvalidDataException();
                        break;
                    default: throw new InvalidDataException();
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                report.Error("restore", entry.Path, ex);
            }
        }

        // Only after every ordinary payload has been written.
        foreach (var (entry, target) in links)
        {
            try
            {
                var path = Path.Combine(destination, entry.Path);
                if (entry.DirectoryLink) Directory.CreateSymbolicLink(path, target);
                else File.CreateSymbolicLink(path, target);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                report.Error("restore-link", entry.Path, ex);
            }
        }
    }
}
