// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.RegularExpressions;

namespace Unilacrum.Prefabs;

internal sealed partial class ShaderLabCompiler
{
    internal static bool IsLilToonShader(string? file) => LilToonDirectory(file) != null;

    static string? LilToonDirectory(string? file)
    {
        if (file == null || !file.EndsWith(".shader", StringComparison.OrdinalIgnoreCase)) return null;
        static string? Package(string directory) =>
            File.Exists(Path.Combine(directory, "Includes", "lil_pipeline_brp.hlsl")) ? directory : null;
        // A linked package uses its project layout. A lone shader link may
        // instead reference a package whose headers live beside its target.
        return Package(Path.GetDirectoryName(file)!) ??
            (File.Exists(file) && File.ResolveLinkTarget(file, true) is FileInfo target
                ? Package(target.DirectoryName!) : null);
    }

    // Keep emission switchable on Multi; other keywords are specialized per material.
    static Choice[] LilToonChoices(string program) =>
        Regex.IsMatch(program, @"(?m)^[ \t]*#pragma[ \t]+shader_feature_local[ \t]+_EMISSION\b")
            ? [new Choice(true, ["", "_EMISSION"])] : [];

    static string PackageProgram((string Shared, string Body) parts, string defines, string keywords)
    {
        // These headers are staged with their notices by Build(). Shared
        // configuration macros must precede the built-in BRP headers.
        static string Strip(string text) => string.Join("\n", text.Split('\n').Select(l => l.TrimEnd())
            .Where(l => l.Length != 0 && !l.TrimStart().StartsWith("#pragma", StringComparison.Ordinal))
            .Select(l => l.TrimStart().StartsWith("#", StringComparison.Ordinal) ? l.TrimStart() : l));
        return keywords + Strip(parts.Shared) + "\n" + Headers + "\n" + defines + Strip(parts.Body);
    }

    internal static void CopyLilToonFiles(string package, string dir)
    {
        string includes = Path.Combine(package, "Includes");
        File.Copy(Path.Combine(package, "..", "LICENSE"), Path.Combine(dir, "liltoon-license.txt"));
        string notices = Path.Combine(package, "..", "Third Party Notices.md");
        if (File.Exists(notices))
            File.Copy(notices, Path.Combine(dir, "liltoon-notices.md"));
        foreach (string path in Directory.EnumerateFiles(includes, "*.hlsl"))
        {
            string file = Path.GetFileName(path);
            if (file.StartsWith("lil_", StringComparison.Ordinal) || file == "openlit_core.hlsl")
                File.Copy(path, Path.Combine(dir, file));
        }
        string volumes = "VRC Light Volumes";
        if (Directory.Exists(Path.Combine(includes, volumes)))
        {
            string source = Path.Combine(includes, volumes);
            string target = Directory.CreateDirectory(Path.Combine(dir, volumes)).FullName;
            string header = Path.Combine(source, "LightVolumes.cginc");
            File.Copy(header, Path.Combine(target, "LightVolumes.cginc"));
            File.Copy(Path.Combine(source, "license.txt"), Path.Combine(target, "license.txt"));
            // Older Light Volumes headers are self-contained.
            const string config = "LightVolumesBuildConfig.cginc";
            string path = Path.Combine(source, config);
            if (File.Exists(path) || new FileInfo(path).LinkTarget != null ||
                File.ReadAllText(header).Contains(config, StringComparison.Ordinal))
                File.Copy(path, Path.Combine(target, config));
        }
    }
}
