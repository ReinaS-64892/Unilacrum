// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

if (args.Length != 4 || args[1] != "--trusted")
{
    Console.Error.WriteLine("bash checks/check-project.sh --trusted PROJECT NEW_REPORT_DIRECTORY");
    Console.Error.WriteLine("Unity executes scripts and packages from the project. Use trusted projects only.");
    return 2;
}
var repo = args[0];
var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[2]));
var output = Path.GetFullPath(args[3]);
if (!Directory.Exists(source) || Path.Exists(output) || Inside(output, source) ||
    Inside(Path.GetFullPath(Path.GetTempPath()), source) || HasLink(source) || HasLink(output))
{
    Console.Error.WriteLine("Use real paths to an existing project and a new report directory. Keep output and TMPDIR outside the project.");
    return 2;
}
Directory.CreateDirectory(output);
var project = Directory.CreateTempSubdirectory("unilacrum-report-").FullName;
var editorLog = Path.Combine(output, "editor.log");
var report = new JsonObject { ["project"] = Path.GetFileName(source), ["scope"] = "hierarchy, GameObject attributes and local TRS" };
var entries = new JsonArray();
var counts = new Dictionary<string, int>();
var targets = new List<string>();
var plugins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
var version = Environment.GetEnvironmentVariable("UnityVersion") ?? "6000.0.67f1";
var data = Environment.GetEnvironmentVariable("UnityData") ??
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Unity/Hub/Editor", version, "Editor/Data");
data = Path.GetFullPath(data);
var status = "error";
try
{
    report["targetEditor"] = version;
    var versionLine = File.ReadLines(Path.Combine(source, "ProjectSettings/ProjectVersion.txt"))
        .First(line => line.StartsWith("m_EditorVersion: "));
    report["sourceEditor"] = versionLine.Split(' ', 2)[1].Trim();
    foreach (var folder in new[] { "Assets", "Packages", "ProjectSettings" })
        Snapshot(folder);
    targets.Sort(StringComparer.Ordinal);
    report["files"] = targets.Count;
    File.WriteAllLines(Path.Combine(project, "targets.txt"), targets);
    var editor = Path.GetFullPath(Path.Combine(data, "../Unity"));
    if (!File.Exists(editor)) throw new FileNotFoundException("Editor not installed", editor);
    Run("dotnet", ["build", Path.Combine(repo, "unity"), "-c", "Release",
        "-p:UnityManaged=" + Path.Combine(data, "Managed/UnityEngine")], false);
    var stage = Path.Combine(project, "Assets", "UnilacrumProbe-" + Guid.NewGuid().ToString("N"), "Editor");
    Directory.CreateDirectory(stage);
    File.Copy(Path.Combine(repo, "checks/ProjectProbe.cs"), Path.Combine(stage, "ProjectProbe.cs"));
    foreach (var name in new[] { "Unilacrum.Exchange", "Unilacrum.Unity.Runtime", "Google.Protobuf", "System.Runtime.CompilerServices.Unsafe" })
    {
        string dll = name + ".dll";
        var built = Path.Combine(repo, "unity/bin/Release/netstandard2.1", dll);
        if (plugins.TryGetValue(dll, out var existing))
        {
            if (!File.ReadAllBytes(existing).SequenceEqual(File.ReadAllBytes(built)))
                throw new IOException($"Conflicting plugin {dll}. Check dependency versions.");
        }
        else File.Copy(built, Path.Combine(stage, dll));
    }
    Run(editor, ["-batchmode", "-nographics", "-quit", "-projectPath", project,
        "-logFile", editorLog, "-executeMethod", "UnilacrumProjectProbe.Run"], true);
    var probe = JsonNode.Parse(File.ReadAllText(Path.Combine(project, "probe.json")))!;
    report["actualEditor"] = probe["editor"]!.GetValue<string>();
    entries = probe["entries"]!.AsArray();
    if (!targets.SequenceEqual(entries.Select(e => e!["path"]!.GetValue<string>())))
        throw new InvalidDataException("Incomplete probe results");
    foreach (var entry in entries)
    {
        var key = entry!["status"]!.GetValue<string>();
        counts[key] = counts.GetValueOrDefault(key) + 1;
    }
    if (report["actualEditor"]!.GetValue<string>() != version)
        throw new IOException("Unexpected Unity version.");
    status = counts.ContainsKey("failed") ? "failed" :
        counts.ContainsKey("partial") ? "partial" :
        counts.ContainsKey("matched") ? "matched" : "untested";
}
catch (Exception ex)
{
    report["error"] = ex.Message;
    Console.Error.WriteLine(ex.Message);
}
finally
{
    try { Directory.Delete(project, true); }
    catch (IOException ex) { report["cleanupWarning"] = ex.Message; }
}
report["status"] = status;
report["counts"] = JsonSerializer.SerializeToNode(counts);
report["entries"] = entries.DeepClone();
File.WriteAllText(Path.Combine(output, "report.json"), report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
var md = new StringBuilder("# Unilacrum 互換性検証\n\n");
md.AppendLine($"**{status}**　Unity {report["sourceEditor"]?.ToString() ?? "?"} → {report["actualEditor"] ?? report["targetEditor"]}");
md.AppendLine("\n比較対象は名前、階層、兄弟順、Active・Tag・Layer・StaticFlags、ローカル位置・回転・スケール。partial は省略あり、unityOnly は Unity 読込のみ、skipped は対象外。");
md.AppendLine("\n" + string.Join(" / ", counts.Select(c => $"{c.Key} {c.Value}")));
if (report["error"] != null) md.AppendLine("\n" + Cell(report["error"]));
md.AppendLine("\n|ファイル|結果|ノード|省略数|詳細・最初の省略|\n|---|---|---:|---:|---|");
foreach (var row in entries)
{
    var losses = row!["losses"]?.AsArray();
    md.AppendLine($"|{Cell(row["path"])}|{row["status"]}|{row["nodes"]}|{losses?.Count ?? 0}|{Cell(losses?.FirstOrDefault() ?? row["detail"])}|");
}
File.WriteAllText(Path.Combine(output, "report.md"), md.ToString());
Console.WriteLine($"{status} — {output}/report.md");
return status switch { "matched" => 0, "error" => 2, _ => 1 };

static string Cell(JsonNode? value) => (value?.ToString() ?? "").Replace("|", "&#124;").Replace("<", "&lt;").ReplaceLineEndings(" ");
static bool Inside(string path, string root) =>
    path == root || path.StartsWith(Path.TrimEndingDirectorySeparator(root) + "/", StringComparison.Ordinal);

static bool HasLink(string path)
{
    for (DirectoryInfo? dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
        if (dir.LinkTarget != null) return true;
    return false;
}

void Snapshot(string relative)
{
    var input = Path.Combine(source, relative);
    var dest = Path.Combine(project, relative);
    var flags = File.GetAttributes(input);
    if (flags.HasFlag(FileAttributes.ReparsePoint)) throw new IOException($"Unsupported link: {relative}");
    if (flags.HasFlag(FileAttributes.Directory))
    {
        Directory.CreateDirectory(dest);
        foreach (var child in Directory.EnumerateFileSystemEntries(input))
            Snapshot(Path.Combine(relative, Path.GetFileName(child)));
        return;
    }
    if (relative.Contains('\n') || relative.Contains('\r')) throw new IOException("Newlines in paths unsupported");
    var file = Path.GetFileName(input);
    if (relative.StartsWith("Assets/") && !relative.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
        targets.Add(relative);
    if (Path.GetExtension(file).ToLowerInvariant() is ".bundle" or ".unity3d" or ".assetbundle") return;
    if (file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
    {
        if (file.StartsWith("UnityEngine.") || file.StartsWith("UnityEditor."))
            throw new IOException($"Unity binary excluded: {relative}");
        plugins[file] = dest;
    }
    File.Copy(input, dest);
}

void Run(string command, string[] arguments, bool unity)
{
    var start = new ProcessStartInfo(command) { WorkingDirectory = project };
    foreach (string arg in arguments) start.ArgumentList.Add(arg);
    if (unity)
    {
        start.Environment["UPM_CACHE_ROOT"] = Path.Combine(project, "upm");
        start.Environment["XDG_CACHE_HOME"] = Path.Combine(project, "cache");
    }
    using var process = Process.Start(start)!;
    if (!process.WaitForExit(30 * 60 * 1000))
    {
        process.Kill(true);
        process.WaitForExit();
        throw new TimeoutException($"{command} timed out");
    }
    if (process.ExitCode != 0) throw new IOException($"{command} exited with {process.ExitCode}. See console or editor.log.");
}
