using System.Text;
using System.Text.Json;

namespace Unilacrum.ProjectTest;

// Only application-defined labels, counters and numeric positions may enter the shareable DTO.
internal sealed record Difference(string Stage, string Code, string File, string Kind,
    int Document, string Position, int LineBefore, int LineAfter, string Reason);

internal sealed class Report
{
    readonly Dictionary<string, string> paths = new(StringComparer.Ordinal);
    readonly List<Difference> examples = [];
    readonly Dictionary<string, int> reasons = [];
    readonly List<Difference> localIssues = [];
    public bool CheckScenes;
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
        ".cs" => "Script", ".json" => "JSON", ".yaml" or ".yml" => "YAML",
        _ => "Other"
    };

    public void Issue(string stage, string code, string file, string reason, bool incomplete = false,
        int document = 0, string position = "", int before = 0, int after = 0)
    {
        if (incomplete) Incomplete++; else Changes++;
        if (stage.StartsWith("scene-", StringComparison.Ordinal))
        {
            if (incomplete) SceneIncomplete++; else SceneChanges++;
        }
        var id = Id(file);
        reasons[code] = reasons.GetValueOrDefault(code) + 1;
        var item = new Difference(stage, code, id, Kind(file), document, position, before, after, reason);
        if (examples.Count < 500) examples.Add(item);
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
            UnauthorizedAccessException => ("Access", "読み書き権限を確認"),
            DecoderFallbackException => ("Encoding", "UTF-8 として読めない"),
            InvalidDataException => ("InvalidData", "文書構造またはパッケージ整合性の検査に失敗"),
            YamlDotNet.Core.YamlException => ("YamlSyntax", "YAML 構文の読取または出力に失敗"),
            NotSupportedException => ("Unsupported", "未対応の形式またはバージョン"),
            IOException => ("IO", "ファイル操作に失敗。空き容量とファイルの状態を確認"),
            _ => ("Unexpected", "変換処理で予期しないエラー")
        };
        Issue(stage, code, file, reason, true);
    }

    public void Save(string output)
    {
        var options = new JsonSerializerOptions { WriteIndented = true };
        var local = Path.Combine(output, "private");
        File.WriteAllText(Path.Combine(local, "files.json"),
            JsonSerializer.Serialize(paths.ToDictionary(p => p.Value, p => p.Key), options));
        File.WriteAllText(Path.Combine(local, "issues.json"), JsonSerializer.Serialize(localIssues, options));
        var share = Directory.CreateDirectory(Path.Combine(output, "share")).FullName;
        var projectChanges = Changes - SceneChanges;
        var projectIncomplete = Incomplete - SceneIncomplete;
        var summary = new { Status, Changes, Incomplete, ProjectChanges = projectChanges,
            ProjectIncomplete = projectIncomplete, CheckScenes, Scenes, SceneChanges, SceneIncomplete, YamlFiles, ByteFiles, Directories,
            References, RemappedIds, Counts = reasons, Examples = examples };
        File.WriteAllText(Path.Combine(share, "report.json"), JsonSerializer.Serialize(summary, options));
        var md = new StringBuilder("# Unity プロジェクト構造比較\n\n");
        md.AppendLine($"**{Status}**　差分 {Changes} 件、未検証・エラー {Incomplete} 件");
        md.AppendLine($"\nYAML {YamlFiles} 件、バイト比較 {ByteFiles} 件、フォルダー {Directories} 件、参照 {References} 件、対応付けた ID 変更 {RemappedIds} 件");
        md.AppendLine("\n対象は Assets、Packages、ProjectSettings。Unity の実行時動作は判定に含めない。");
        md.AppendLine($"\nプロジェクト構造の差分 {projectChanges} 件、未検証 {projectIncomplete} 件");
        if (CheckScenes)
            md.AppendLine($"\nSceneDocument の比較完了 {Scenes} 件、差分 {SceneChanges} 件、範囲外・未検証 {SceneIncomplete} 件");
        foreach (var pair in reasons) md.AppendLine($"\n- {pair.Key} × {pair.Value}");
        md.AppendLine("\n最初の 500 件まで掲載。文書と行は 1 始まり、0 は該当なし。\n");
        md.AppendLine("|工程|番号|種別|文書|位置|元行|復元行|分類|理由|\n|---|---|---|---|---|---|---|---|---|");
        foreach (var d in examples)
            md.AppendLine($"|{d.Stage}|{d.File}|{d.Kind}|{d.Document}|{d.Position}|{d.LineBefore}|{d.LineAfter}|{d.Code}|{d.Reason}|");
        File.WriteAllText(Path.Combine(share, "report.md"), md.ToString());
    }
}
