// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json;

namespace Unilacrum.ProjectTest;

// Only application-defined labels, counters and numeric positions may enter the shareable DTO.
internal sealed record Difference(string Stage, string Code, string File, string Kind,
    int Document, string Position, int LineBefore, int LineAfter, string Reason, string DirectoryId,
    int? ClassId, string? Script, int? ErrorCode);

internal sealed class Report : IDisposable
{
    private StreamWriter? issueLog;
    public void StartIssueLog(string directory) =>
        issueLog = new StreamWriter(File.Open(Path.Combine(directory, "issues.jsonl"), FileMode.CreateNew, FileAccess.Write));
    public void Dispose() => issueLog?.Dispose();

    readonly Dictionary<string, string> paths = new(StringComparer.Ordinal);
    public ComponentStatistics Components { get; } = new();
    readonly Dictionary<(string Stage, string Code, string Kind, int? ClassId, int? Error), List<Difference>> samples = [];
    readonly Dictionary<(string Stage, string Code, string Kind, int? ClassId, int? Error), int> groups = [];
    readonly Dictionary<(string Directory, string Code), int> folders = [];
    readonly HashSet<(string Path, string Code)> excluded = [];
    public required LinkOptions Links { get; init; }
    public int PreservedLinks, FollowedLinks, IgnoredLinks, VerifiedLinks;
    readonly HashSet<(string File, string Code)> parseErrors = [];
    public int SuppressedDuplicates { get; private set; }

    Difference[] Sample()
    {
        // Interleave categories so a burst of identical failures cannot hide later stages.
        return samples.Values.SelectMany(items => items.Select((item, index) => (item, index)))
            .OrderBy(p => p.index).Select(p => p.item).Take(500).ToArray();
    }
    readonly Dictionary<string, int> reasons = [];
    readonly List<Difference> localIssues = [];
    public Dictionary<string, int> VerifiedNonDefaultAttributes { get; } = new()
    {
        ["Active"] = 0, ["Tag"] = 0, ["Layer"] = 0, ["StaticFlags"] = 0
    };
    public Dictionary<string, int> VerifiedSettings { get; } = [];
    public Dictionary<string, int> RenderingLinkReasons { get; } = [];
    public Dictionary<string, int> RenderingReferenceStatus { get; } = [];
    public Dictionary<string, int> VerifiedByteAssets { get; } = [];
    public int VerifiedLinkedRenderers;
    public int VerifiedPrefabInstances, VerifiedStripped, VerifiedOverrides;
    public bool CheckModel, CheckScenes;
    public int SceneModels, SceneDocuments, GenericDocuments, DetachedDocuments;
    public int ComparedDocuments, MatchedDocuments;
    public int Scenes, SceneChanges, SceneIncomplete;
    public int Changes, Incomplete, YamlFiles, ByteFiles, Directories, References, RemappedIds;
    public string Status => Changes > 0 ? "different" : Incomplete > 0 ? "incomplete" : "matched";

    public string Id(string path)
    {
        if (!paths.TryGetValue(path, out var id)) paths.Add(path, id = $"F{paths.Count + 1:D6}");
        return id;
    }

    static string Kind(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".prefab" => "Prefab", ".unity" => "Scene", ".mat" => "Material",
        ".meta" => "Meta", ".asset" => "Asset", ".fbx" => "Model",
        ".cs" => "Script", ".json" => "JSON",
        ".dll" => "Assembly", ".asmdef" or ".asmref" => "AssemblyDefinition",
        ".png" or ".jpg" or ".jpeg" or ".tga" or ".psd" or ".exr" => "Texture",
        ".wav" or ".ogg" or ".mp3" => "Audio", ".shader" or ".hlsl" or ".cginc" => "Shader",
        ".anim" or ".controller" or ".overridecontroller" => "Animation",
        ".md" or ".txt" or ".xml" => "Text", ".zip" or ".tar" or ".gz" => "Archive",
        ".unity3d" or ".assetbundle" or ".bundle" => "ExcludedBundle",
        ".bytes" or ".bin" => "Binary", ".yaml" or ".yml" => "YAML",
        _ => "Other"
    };

    public void Issue(string stage, string code, string file, string reason, bool incomplete = false,
        int document = 0, string position = "", int before = 0, int after = 0,
        int? classId = null, string? script = null, int? errorCode = null)
    {
        if ((stage == "inventory" && (code == "Excluded" || code.StartsWith("Link", StringComparison.Ordinal)) && !excluded.Add((file, code))) ||
            (stage is "parse" or "index" && !parseErrors.Add((file, code))))
        {
            SuppressedDuplicates++;
            return;
        }
        if (incomplete) Incomplete++; else Changes++;
        if (stage.StartsWith("scene-", StringComparison.Ordinal))
        {
            if (incomplete) SceneIncomplete++; else SceneChanges++;
        }
        var id = Id(file);
        reasons[code] = reasons.GetValueOrDefault(code) + 1;
        var folder = Id(Path.GetDirectoryName(file) ?? ".");
        var item = new Difference(stage, code, id, Kind(file), document, position, before, after,
            reason, folder, classId, script, errorCode);
        var group = (stage, code, item.Kind, classId, errorCode);
        groups[group] = groups.GetValueOrDefault(group) + 1;
        folders[(folder, code)] = folders.GetValueOrDefault((folder, code)) + 1;
        if (!samples.TryGetValue(group, out var bucket)) samples[group] = bucket = [];
        if (bucket.Count < 500) bucket.Add(item);
        issueLog?.WriteLine(JsonSerializer.Serialize(item));
        if (localIssues.Count < 10000) localIssues.Add(item);
    }

    public void Error(string stage, string file, Exception error)
    {
        // Never serialize Message, Data, StackTrace, YAML values or exception type names.
        if ((error.InnerException ?? error) is YamlDotNet.Core.YamlException syntax)
        {
            Issue(stage, "YamlSyntax", file, "YAML 構文を処理できない", true, before: (int)syntax.Start.Line);
            return;
        }
        var (code, reason) = error switch
        {
            CoverageException { Limit: CoverageLimit.YamlTooLarge } => ("YamlTooLarge", "YAML の検査上限 128 MiB を超過"),
            CoverageException { Limit: CoverageLimit.NulInPrefix } => ("NulInPrefix", "先頭 4096 バイト以内に NUL を検出"),
            CoverageException { Limit: CoverageLimit.MissingHeader } => ("MissingHeader", "先頭の Unity 文書ヘッダーを確認できない"),
            FileNotFoundException => ("FileNotFound", "列挙後にファイルが見つからない"),
            DirectoryNotFoundException => ("DirectoryNotFound", "親ディレクトリが見つからない"),
            PathTooLongException => ("PathTooLong", "パス長の制限を超過"),
            IOException io when io.HResult == unchecked((int)0x80070020) => ("SharingViolation", "ファイル共有違反"),
            IOException io when io.HResult == unchecked((int)0x80070070) => ("DiskFull", "空き容量不足"),
            UnauthorizedAccessException => ("Access", "読み書き権限を確認"),
            DecoderFallbackException => ("Encoding", "UTF-8 として読めない"),
            InvalidDataException => ("InvalidData", "文書構造またはパッケージ整合性の検査に失敗"),
            YamlDotNet.Core.YamlException => ("YamlSyntax", "YAML 構文の読取または出力に失敗"),
            NotSupportedException => ("Unsupported", "未対応の形式またはバージョン"),
            IOException => ("IO", "ファイル操作に失敗。空き容量とファイルの状態を確認"),
            _ => ("Unexpected", "変換処理で予期しないエラー")
        };
        Issue(stage, code, file, reason, true,
            errorCode: error is IOException or UnauthorizedAccessException ? error.HResult : null);
    }

    public void Save(string output)
    {
        var options = new JsonSerializerOptions { WriteIndented = true };
        var local = Path.Combine(output, "private");
        File.WriteAllText(Path.Combine(local, "files.json"),
            JsonSerializer.Serialize(paths.ToDictionary(p => p.Value, p => p.Key), options));
        File.WriteAllText(Path.Combine(local, "issues.json"), JsonSerializer.Serialize(localIssues, options));
        if (CheckScenes)
            File.WriteAllText(Path.Combine(local, "scripts.json"), JsonSerializer.Serialize(Components.LocalScripts, options));
        var examples = Sample();
        var breakdown = groups.OrderByDescending(g => g.Value).Select(g => new
        {
            g.Key.Stage, g.Key.Code, g.Key.Kind, g.Key.ClassId, g.Key.Error, Count = g.Value
        });
        var hotspots = folders.OrderByDescending(g => g.Value).Take(100)
            .Select(g => new { g.Key.Directory, g.Key.Code, Count = g.Value });
        var share = Directory.CreateDirectory(Path.Combine(output, "share")).FullName;
        var projectChanges = Changes - SceneChanges;
        var projectIncomplete = Incomplete - SceneIncomplete;
        var summary = new { FormatVersion = 2, Status, SuppressedDuplicates,
            Breakdown = breakdown, DirectoryHotspots = hotspots, Components.ImportOutcomes,
            VerifiedPrefabInstances, VerifiedStripped, VerifiedOverrides,
            VerifiedSettings, VerifiedLinkedRenderers, RenderingLinkReasons, RenderingReferenceStatus,
            VerifiedNonDefaultAttributes, Components.Classes, Scripts = Components.ScriptCounts, Changes, Incomplete, ProjectChanges = projectChanges,
            LinkMode = Links.Mode.ToString(), PreservedLinks, FollowedLinks, IgnoredLinks, VerifiedLinks,
            VerifiedByteAssets, CheckModel, SceneModels, SceneDocuments, GenericDocuments, DetachedDocuments,
            ComparedDocuments, MatchedDocuments,
            ProjectIncomplete = projectIncomplete, CheckScenes, Scenes, SceneChanges, SceneIncomplete, YamlFiles, ByteFiles, Directories,
            References, RemappedIds, Counts = reasons, Examples = examples };
        File.WriteAllText(Path.Combine(share, "report.json"), JsonSerializer.Serialize(summary, options));
        var md = new StringBuilder("# Unity プロジェクト構造比較\n\n");
        md.AppendLine($"**{Status}**　差分 {Changes} 件、未検証・エラー {Incomplete} 件");
        md.AppendLine($"\nYAML {YamlFiles} 件、バイト比較 {ByteFiles} 件、フォルダー {Directories} 件、参照 {References} 件、対応付けた ID 変更 {RemappedIds} 件");
        md.AppendLine($"\n構造一致 {MatchedDocuments} / 比較文書 {ComparedDocuments}、シーンモデル経由 {SceneDocuments}、汎用文書 {GenericDocuments}（うち未接続 {DetachedDocuments}）");
        md.AppendLine($"\nリンク {Links.Mode}　保持 {PreservedLinks}、実体化 {FollowedLinks}、除外 {IgnoredLinks}、リンク一致 {VerifiedLinks}");
        md.AppendLine("\n対象は Assets、Packages、ProjectSettings。Unity の実行時動作は判定に含めない。");
        md.AppendLine($"\nプロジェクト構造の差分 {projectChanges} 件、未検証 {projectIncomplete} 件");
        if (CheckScenes)
            md.AppendLine($"\nSceneDocument の比較完了 {Scenes} 件、差分 {SceneChanges} 件、範囲外・未検証 {SceneIncomplete} 件");
        foreach (var pair in reasons) md.AppendLine($"\n- {pair.Key} × {pair.Value}");
        md.AppendLine($"\n重複排除 {SuppressedDuplicates} 件。ディレクトリ別上位と全分類は JSON を参照。");
        if (CheckScenes)
        {
            md.AppendLine($"\n往復一致した PrefabInstance {VerifiedPrefabInstances} 件、プロパティ変更 {VerifiedOverrides} 件、stripped 文書 {VerifiedStripped} 件");
            md.AppendLine($"\n往復一致したシーン設定 {VerifiedSettings.Values.Sum()} 件、参照形式の描画ノード {VerifiedLinkedRenderers} 件");
            md.AppendLine("描画参照の照合状況（元プロジェクトの Assets 内）");
            foreach (var pair in RenderingReferenceStatus) md.AppendLine($"- {pair.Key} × {pair.Value}");
            md.AppendLine("\n既定値以外の GameObject 属性の往復一致件数");
            foreach (var pair in VerifiedNonDefaultAttributes) md.AppendLine($"- {pair.Key} × {pair.Value}");
            md.AppendLine("\n|ClassID|文書数|ファイル数|汎用往復一致|省略|取込失敗ファイル内|\n|---|---|---|---|---|---|");
            foreach (var (cls, stats) in Components.Classes.OrderByDescending(c => c.Value.Seen))
                md.AppendLine($"|{cls}|{stats.Seen}|{stats.Files}|{stats.VerifiedGeneric}|{stats.Omitted}|{stats.ImportFailed}|");
        }
        md.AppendLine("\n各分類から順に合計最大 500 件を掲載。文書と行は 1 始まり、0 は該当なし。\n");
        md.AppendLine("|工程|番号|種別|文書|位置|元行|復元行|分類|ClassID|スクリプト|理由|\n|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var d in examples)
            md.AppendLine($"|{d.Stage}|{d.File}|{d.Kind}|{d.Document}|{d.Position}|{d.LineBefore}|{d.LineAfter}|{d.Code}|{d.ClassId}|{d.Script}|{d.Reason}|");
        File.WriteAllText(Path.Combine(share, "report.md"), md.ToString());
    }
}
