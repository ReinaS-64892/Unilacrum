using Unilacrum.ProjectTest;

bool model = args is ["run", _, _, "--model"];
bool scenes = args is ["run", _, _, "--scenes"];
if (scenes || model) args = args[..^1];
if (args is not (["run", _, _] or ["restore", _, _] or ["compare", _, _, _]))
{
    Console.Error.WriteLine("Usage: ProjectRoundTrip run PROJECT NEW_OUTPUT [--scenes | --model] | restore PROJECT_ULAC NEW_OUTPUT | compare ORIGINAL RESTORED NEW_OUTPUT");
    return 2;
}
var source = Path.GetFullPath(args[1]);
var output = Path.GetFullPath(args[^1]);
var local = Path.Combine(output, "private");
bool restoreOnly = args[0] == "restore";
var restored = args[0] != "compare" ? Path.Combine(local, "Restored") : Path.GetFullPath(args[2]);
var inputs = args[0] == "compare" ? new[] { source, restored } : new[] { source };
if (Path.Exists(output) || Tree.HasLink(output) || inputs.Any(p =>
    (restoreOnly ? !File.Exists(p) : !Directory.Exists(p)) || Tree.HasLink(p) || !Path.GetRelativePath(p, output).StartsWith(".." + Path.DirectorySeparatorChar)))
{
    Console.Error.WriteLine("Use existing input paths and a new output directory outside them. Links are unsupported.");
    return 2;
}
using var report = new Report { CheckScenes = scenes, CheckModel = model };
var stage = "setup";
try
{
    Directory.CreateDirectory(output);
    if (OperatingSystem.IsWindows()) Directory.CreateDirectory(local);
    else Directory.CreateDirectory(local, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    report.StartIssueLog(local);
    Unilacrum.ProjectTest.Wire.ProjectManifest? packed = null;
    if (args[0] == "run")
    {
        var package = Path.Combine(local, "project.ulac");
        stage = "pack";
        packed = ProjectPackage.Pack(source, package, report);
        stage = "restore";
        ProjectPackage.Restore(package, restored, report);
    }
    if (restoreOnly)
    {
        stage = "restore";
        ProjectPackage.Restore(source, restored, report);
    }
    else
    {
        stage = "compare";
        new ProjectComparison(report).Compare(source, restored, packed);
    }
    if (scenes)
    {
        stage = "scene-index";
        SceneChecks.Run(source, local, report);
    }
}
catch (Exception error) when (error is not OutOfMemoryException)
{
    report.Error(stage, ".", error);
}
if (restoreOnly)
{
    Console.WriteLine(report.Incomplete == 0 ? "Restored private/Restored. No comparison performed." : "Incomplete restore.");
    return report.Incomplete == 0 ? 0 : 2;
}
try
{
    report.Save(output);
    Console.WriteLine($"{report.Status} — share/report.json, share/report.md. Keep private/ local.");
    return report.Incomplete > 0 ? 2 : report.Changes > 0 ? 1 : 0;
}
catch (Exception)
{
    Console.Error.WriteLine("Report write failed. Check output permissions and disk space.");
    return 2;
}
