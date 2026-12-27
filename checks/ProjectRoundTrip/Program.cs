// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum.ProjectTest;

static int Usage()
{
    Console.Error.WriteLine("ProjectRoundTrip run PROJECT NEW_OUTPUT [--scenes | --model] | compare ORIGINAL RESTORED NEW_OUTPUT | restore PROJECT_ULAC NEW_OUTPUT");
    Console.Error.WriteLine("run/compare: [--links ignore|preserve|follow]  all: [--link-root DIR]...");
    return 2;
}

int required = args.FirstOrDefault() == "compare" ? 4 : 3;
if (args.Length < required || args[0] is not ("run" or "compare" or "restore")) return Usage();
bool model = false, scenes = false;
LinkMode? policy = null;
var linkRoots = new List<string>();
for (int i = required; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--model" when args[0] == "run" && !scenes && !model: model = true; break;
        case "--scenes" when args[0] == "run" && !scenes && !model: scenes = true; break;
        case "--links" when args[0] != "restore" && policy == null && i + 1 < args.Length:
            policy = args[++i] switch
            {
                "ignore" => LinkMode.Ignore, "preserve" => LinkMode.Preserve, "follow" => LinkMode.Follow, _ => null
            };
            if (policy == null) return Usage();
            break;
        case "--link-root" when i + 1 < args.Length:
            var root = Path.GetFullPath(args[++i]);
            if (!Directory.Exists(root) || Tree.HasLink(root)) return Usage();
            linkRoots.Add(root);
            break;
        default: return Usage();
    }
}
args = args[..required];
var source = Path.GetFullPath(args[1]);
var output = Path.GetFullPath(args[^1]);
var local = Path.Combine(output, "private");
bool restoreOnly = args[0] == "restore";
var restored = args[0] != "compare" ? Path.Combine(local, "Restored") : Path.GetFullPath(args[2]);
var inputs = args[0] == "compare" ? new[] { source, restored } : new[] { source };
if (Path.Exists(output) || Tree.HasLink(output) || inputs.Any(p =>
    (restoreOnly ? !File.Exists(p) : !Directory.Exists(p)) || Tree.HasLink(p) || !Path.GetRelativePath(p, output).StartsWith(".." + Path.DirectorySeparatorChar)))
{
    Console.Error.WriteLine("Use existing input paths and a new output directory outside them. Input and output roots must not be links.");
    return 2;
}
using var report = new Report
{
    CheckScenes = scenes, CheckModel = model,
    Links = new LinkOptions(policy ?? LinkMode.Ignore, linkRoots, output)
};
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
        SceneChecks.Run(report.Links.Mode == LinkMode.Follow ? restored : source, local, report);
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
