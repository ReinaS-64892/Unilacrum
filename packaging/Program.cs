using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

var baseUrl = args.Length > 0 ? args[0].TrimEnd('/') + "/" : "http://127.0.0.1:8765/";
if (args.Length > 1 || !Uri.TryCreate(baseUrl, UriKind.Absolute, out var url) ||
    (url.Scheme != "https" && !(url.IsLoopback && url.Scheme == "http")) ||
    url.Query != "" || url.Fragment != "" || url.UserInfo != "")
    throw new ArgumentException("Expected an HTTPS directory URL or a loopback HTTP URL.");

var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
var output = Environment.GetEnvironmentVariable("UNILACRUM_DIST") ?? Path.Combine(repo, "dist");
Directory.CreateDirectory(output);
var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
void Add(string dest, string source) => files.Add(dest, File.ReadAllBytes(Path.Combine(repo, source)));
Add("package.json", "packaging/package.json");
if (File.Exists(Path.Combine(repo, "LICENSE")))
    Add("LICENSE.md", "LICENSE");
Add("Third Party Notices.md", "packaging/ThirdPartyNotices.md");
Add("README.md", "packaging/README.md");
Add("Runtime/UnilacrumLoader.cs", "checks/UnilacrumLoader.cs");
Add("Runtime/Unilacrum.Loader.asmdef", "packaging/Unilacrum.Loader.asmdef");
foreach (var dll in new[] { "Unilacrum", "Unilacrum.Unity.Runtime", "Google.Protobuf", "System.Runtime.CompilerServices.Unsafe" })
    Add($"Runtime/{dll}.dll", Path.Combine(AppContext.BaseDirectory, "Runtime", dll + ".dll"));

var manifest = JsonNode.Parse(files["package.json"])!.AsObject();
var id = manifest["name"]!.GetValue<string>();
var version = manifest["version"]!.GetValue<string>();
var stem = $"{id}-{version}";
var zipName = stem + ".zip";
var zipPath = Path.Combine(output, zipName);
var tgzPath = Path.Combine(output, stem + ".tgz");
static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);

// Keep Unity asset references stable across versions and package managers.
foreach (var path in files.Keys.Append("Runtime").ToArray())
{
    var guid = Hex(SHA256.HashData(Encoding.UTF8.GetBytes(id + "/" + path)))[..32];
    var folder = path == "Runtime" ? "folderAsset: yes\n" : "";
    files.Add(path + ".meta", Encoding.UTF8.GetBytes($"fileFormatVersion: 2\nguid: {guid}\n{folder}"));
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

// Only the listing carries download metadata. The ZIP has no self-reference.
manifest["url"] = new Uri(url, zipName).AbsoluteUri;
manifest["zipSHA256"] = Hex(SHA256.HashData(File.ReadAllBytes(zipPath)));
var listing = new JsonObject
{
    ["name"] = "Unilacrum",
    ["id"] = id + ".repository",
    ["url"] = new Uri(url, "index.json").AbsoluteUri,
    ["packages"] = new JsonObject
    {
        [id] = new JsonObject { ["versions"] = new JsonObject { [version] = manifest } }
    }
};
File.WriteAllText(Path.Combine(output, "index.json"),
    listing.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
Console.WriteLine($"UPM: {tgzPath}\nVPM: {zipPath}\nRepository URL after hosting: {listing["url"]}");
