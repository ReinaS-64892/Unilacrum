// SPDX-License-Identifier: AGPL-3.0-or-later
// File-based .NET 10 app. Unity and MSBuild can both preserve a Packages/
// symlink in their paths. Resolve it before evaluating any ProjectReference.
using System.Diagnostics;

string Required(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
    ? value : throw new InvalidOperationException($"Missing {key}.");
string Physical(string path) => Directory.ResolveLinkTarget(path, true)?.FullName ?? Path.GetFullPath(path);

var package = Physical(Required("ULAC_PACKAGE"));
var run = Required("ULAC_BUILD_DIR");
var checkout = Path.GetFullPath(Path.Combine(package, "../.."));
if (Directory.Exists(Path.Combine(package, "Source~"))) checkout = Path.Combine(package, "Source~");
if (!File.Exists(Path.Combine(checkout, "src/Unilacrum/Unilacrum.csproj")))
{
    checkout = Environment.GetEnvironmentVariable("UNILACRUM_ROOT");
    if (string.IsNullOrWhiteSpace(checkout) || !Path.IsPathFullyQualified(checkout) ||
        !File.Exists(Path.Combine(checkout, "src/Unilacrum/Unilacrum.csproj")))
    {
        Console.Error.WriteLine("Link the package from a Unilacrum checkout or set UNILACRUM_ROOT to its full path.");
        return 2;
    }
}

if (Directory.Exists(run)) throw new IOException("Expected a new build directory.");
if (OperatingSystem.IsWindows()) Directory.CreateDirectory(run);
else Directory.CreateDirectory(run, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

var sdkBase = Physical(Required("ULAC_SDK_BASE"));
var sdkAvatars = Physical(Required("ULAC_SDK_AVATARS"));
foreach (string tool in new[] { "Capture", "Writer" })
{
    var build = new ProcessStartInfo("dotnet") {
        WorkingDirectory = Path.Combine(package, "Tools~", tool),
        UseShellExecute = false,
        ArgumentList = { "build", "--configuration", "Release", "--artifacts-path", Path.Combine(run, "tools") }
    };
    build.Environment["UnilacrumRoot"] = checkout;
    build.Environment["UlacBasePlugins"] = Path.Combine(sdkBase, "Runtime/VRCSDK/Plugins");
    build.Environment["UlacAvatarPlugins"] = Path.Combine(sdkAvatars, "Runtime/VRCSDK/Plugins");
    using var process = Process.Start(build) ?? throw new InvalidOperationException("Cannot start dotnet.");
    process.WaitForExit();
    if (process.ExitCode != 0) return process.ExitCode;
}

return 0;
