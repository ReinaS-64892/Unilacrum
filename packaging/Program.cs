// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;

if (args.Length != 0)
    throw new ArgumentException("Package generation takes no arguments.");

var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
var output = Environment.GetEnvironmentVariable("UNILACRUM_DIST") ?? Path.Combine(repo, "dist");
Directory.CreateDirectory(output);
var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
void Add(string dest, string source) => files.Add(dest, File.ReadAllBytes(Path.Combine(repo, source)));
Add("package.json", "packaging/package.json");
Add("LICENSE.md", "LICENSE");
Add("AdditionRef-Unilacrum-Unity-VRCSDK-exception.txt", "AdditionRef-Unilacrum-Unity-VRCSDK-exception.txt");
Add("Third Party Notices.md", "packaging/ThirdPartyNotices.md");
Add("README.md", "packaging/README.md");
Add("Editor/HumanMotionImporter.cs", "editor/HumanMotionImporter.cs");
Add("Editor/AnimationClipExporter.cs", "editor/AnimationClipExporter.cs");
Add("Editor/Unilacrum.Editor.asmdef", "packaging/Unilacrum.Editor.asmdef");
Add("Runtime/UnilacrumLoader.cs", "checks/UnilacrumLoader.cs");
Add("Runtime/Unilacrum.Loader.asmdef", "packaging/Unilacrum.Loader.asmdef");
foreach (var dll in new[] { "Unilacrum.Exchange", "Unilacrum.Unity.Runtime", "Google.Protobuf", "System.Runtime.CompilerServices.Unsafe" })
    Add($"Runtime/{dll}.dll", Path.Combine(AppContext.BaseDirectory, "Runtime", dll + ".dll"));

// Unity ignores directories ending in ~. Preserve the project-relative paths
// so the shipped sources can be built without a checkout.
void Source(string path) => Add("Source~/" + path, path);
const string exchange = "src/Unilacrum.Exchange/Unilacrum.Exchange.csproj";
Source(exchange);
foreach (var item in XDocument.Load(Path.Combine(repo, exchange)).Descendants()
    .Where(e => e.Name.LocalName is "Compile" or "Protobuf"))
{
    var input = Path.Combine(repo, Path.GetDirectoryName(exchange)!, item.Attribute("Include")!.Value);
    Source(Path.GetRelativePath(repo, input).Replace('\\', '/'));
}
Source("unity/Unilacrum.Unity.Runtime.csproj");
Source("unity/EditorLicense.targets");
foreach (var path in Directory.GetFiles(Path.Combine(repo, "unity"), "*.cs"))
    Source("unity/" + Path.GetFileName(path));

var manifest = JsonNode.Parse(files["package.json"])!.AsObject();
var id = manifest["name"]!.GetValue<string>();
var version = manifest["version"]!.GetValue<string>();
var stem = $"{id}-{version}";
var zipName = stem + ".zip";
var zipPath = Path.Combine(output, zipName);
var tgzPath = Path.Combine(output, stem + ".tgz");
static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);

// Keep Unity asset references stable across versions and package managers.
foreach (var path in files.Keys.Append("Runtime").Append("Editor").ToArray())
{
    if (path.StartsWith("Source~/", StringComparison.Ordinal)) continue;
    var guid = Hex(SHA256.HashData(Encoding.UTF8.GetBytes(id + "/" + path)))[..32];
    var folder = path is "Runtime" or "Editor" ? "folderAsset: yes\n" : "";
    var plugin = path.EndsWith(".dll", StringComparison.Ordinal) ? """
        PluginImporter:
          serializedVersion: 2
          platformData:
          - first:
              Any:
            second:
              enabled: 0
              settings: {}
          - first:
              Editor: Editor
            second:
              enabled: 1
              settings:
                CPU: AnyCPU
                OS: AnyOS
        """ : "";
    files.Add(path + ".meta", Encoding.UTF8.GetBytes($"fileFormatVersion: 2\nguid: {guid}\n{folder}{plugin}\n"));
}

var epoch = DateTimeOffset.UnixEpoch.AddYears(10);
using (var zip = new ZipArchive(File.Create(zipPath), ZipArchiveMode.Create))
using (var gzip = new GZipStream(File.Create(tgzPath), CompressionLevel.Optimal))
using (var tar = new TarWriter(gzip, TarEntryFormat.Ustar))
{
    foreach (var (path, bytes) in files)
    {
        var entry = zip.CreateEntry(path);
        entry.LastWriteTime = epoch;
        using (var stream = entry.Open()) stream.Write(bytes);
        using var data = new MemoryStream(bytes);
        tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, "package/" + path)
        {
            DataStream = data, ModificationTime = epoch
        });
    }
}

Console.WriteLine($"UPM: {tgzPath}\nVPM: {zipPath}");
