using Unilacrum.ProjectTest;

bool scenes = args is ["run", _, _, "--scenes"];
if (scenes) args = args[..^1];
if (args is not (["run", _, _] or ["compare", _, _, _]))
{
    Console.Error.WriteLine("Usage: ProjectRoundTrip run PROJECT NEW_OUTPUT [--scenes] | compare ORIGINAL RESTORED NEW_OUTPUT");
    return 2;
}
var source = Path.GetFullPath(args[1]);
var output = Path.GetFullPath(args[^1]);
var local = Path.Combine(output, "private");
var restored = args[0] == "run" ? Path.Combine(local, "Restored") : Path.GetFullPath(args[2]);
var inputs = args[0] == "run" ? new[] { source } : new[] { source, restored };
if (Path.Exists(output) || Tree.HasLink(output) || inputs.Any(p =>
    !Directory.Exists(p) || Tree.HasLink(p) || !Path.GetRelativePath(p, output).StartsWith(".." + Path.DirectorySeparatorChar)))
{
    Console.Error.WriteLine("Use existing project directories and a new output directory outside them. Links are unsupported.");
    return 2;
}
var report = new Report { CheckScenes = scenes };
var stage = "setup";
try
{
    Directory.CreateDirectory(output);
    if (OperatingSystem.IsWindows()) Directory.CreateDirectory(local);
    else Directory.CreateDirectory(local, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    Unilacrum.ProjectTest.Wire.ProjectManifest? packed = null;
    if (args[0] == "run")
    {
        var package = Path.Combine(local, "project.ulac");
        stage = "pack";
        packed = ProjectPackage.Pack(source, package, report);
        stage = "restore";
        ProjectPackage.Restore(package, restored, report);
    }
    stage = "compare";
    new ProjectComparison(report).Compare(source, restored, packed);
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
