// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using Semver;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Unilacrum.Analysis;

internal static class ProjectSymbols
{
    public static SemVersion? Load(ProjectFiles project, AnalysisOptions options)
    {
        var symbols = project.Defines;
        var target = options.Platform == "Editor" ? options.EditorTarget : options.Platform;
        if (options.Platform == "Editor") symbols.Add("UNITY_EDITOR");
        var group = target switch
        {
            "WindowsStandalone32" or "WindowsStandalone64" or "Win" or "Win64" => Standalone("WIN"),
            "LinuxStandalone64" or "Linux64" => Standalone("LINUX"),
            "OSXStandalone" or "OSXUniversal" => Standalone("OSX"),
            "Standalone" => Standalone(null),
            "Android" => Target("Android", "UNITY_ANDROID"),
            "iOS" or "iPhone" => Target("iPhone", "UNITY_IOS"),
            "WebGL" => Target("WebGL", "UNITY_WEBGL"),
            "tvOS" => Target("tvOS", "UNITY_TVOS"),
            "WSA" => Target("Windows Store Apps", "UNITY_WSA"),
            _ => target
        };
        string Standalone(string? suffix)
        {
            symbols.Add("UNITY_STANDALONE");
            if (suffix != null) symbols.Add("UNITY_STANDALONE_" + suffix);
            return "Standalone";
        }
        string Target(string name, string symbol) { symbols.Add(symbol); return name; }

        ReadPlayerSettings(project, group, target);
        return ReadVersion(project);
    }

    private static void ReadPlayerSettings(ProjectFiles project, string group, string target)
    {
        const string settings = "ProjectSettings/ProjectSettings.asset";
        if (project.OptionalFile(settings) is { } yaml)
        {
            try
            {
                var stream = new YamlStream();
                stream.Load(new StringReader(yaml));
                if (stream.Documents.FirstOrDefault()?.RootNode is YamlMappingNode root &&
                    root.Children.TryGetValue("PlayerSettings", out var player) && player is YamlMappingNode node &&
                    node.Children.TryGetValue("scriptingDefineSymbols", out var map) && map is YamlMappingNode values)
                {
                    var legacy = group switch { "Standalone" => "1", "Android" => "7", "iPhone" => "4", "WebGL" => "13", _ => "" };
                    if (values.Children.TryGetValue(group, out var entry) || values.Children.TryGetValue(target, out entry) ||
                        (legacy != "" && values.Children.TryGetValue(legacy, out entry)))
                    {
                        var raw = entry is YamlScalarNode scalar ? scalar.Value : null;
                        foreach (var value in (raw ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                            if (SyntaxFacts.IsValidIdentifier(value)) project.Defines.Add(value);
                            else project.Issues.Add(new("InvalidProjectSymbol", settings));
                    }
                }
            }
            catch (YamlException) { project.Issues.Add(new("InvalidPlayerSettings", settings)); }
        }
    }

    private static SemVersion? ReadVersion(ProjectFiles project)
    {
        var symbols = project.Defines;
        const string versionFile = "ProjectSettings/ProjectVersion.txt";
        if (project.OptionalFile(versionFile) is not { } text) return null;
        var version = VersionRules.Editor(Regex.Match(text, @"(?m)^m_EditorVersion:[ \t]*(\S+)").Groups[1].Value);
        if (version == null || version.Major > 99999 || version.Minor > 100)
        {
            project.Issues.Add(new("InvalidEditorVersion", versionFile));
            return null;
        }
        symbols.Add($"UNITY_{version.Major}");
        symbols.Add($"UNITY_{version.Major}_{version.Minor}");
        symbols.Add($"UNITY_{version.Major}_{version.Minor}_{version.Patch}");
        // Published release lines. Do not enumerate every integer between 2023 and 6000.
        foreach (var (major, last) in new (int, int)[] { (5,6), (2017,4), (2018,4), (2019,4),
                     (2020,3), (2021,3), (2022,3), (2023,2), (6000,5), ((int)version.Major, (int)version.Minor) })
            for (int minor = major is 5 or >= 6000 ? 0 : 1; minor <= Math.Min(last, 100); minor++)
                if (major < version.Major || (major == version.Major && minor <= version.Minor))
                    symbols.Add($"UNITY_{major}_{minor}_OR_NEWER");
        return version;
    }
}
