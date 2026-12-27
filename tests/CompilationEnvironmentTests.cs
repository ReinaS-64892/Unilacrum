// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum.Analysis;
using Xunit;

public sealed class CompilationEnvironmentTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(root, true);

    private void Write(string name, string content)
    {
        var path = Path.Combine(root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    [Fact]
    public void ResolvesLockedTransitiveDependenciesWithoutLeakingDefines()
    {
        Write("Packages/manifest.json", """{"dependencies":{"org.direct":"1.0.0","org.fixed":"2.0.0"}}""");
        Write("Packages/packages-lock.json", """
            {"dependencies":{"org.direct":{"version":"1.1.0","dependencies":{"org.indirect":"2.1.0"}},
                             "org.indirect":{"version":"2.1.0","depth":1,"dependencies":{}}}}
            """);
        Write("Packages/vpm-manifest.json", """
            {"dependencies":{"org.avatar":{"version":"^3.9.0"}},
             "locked":{"org.avatar":{"version":"3.10.6","dependencies":{"org.base":"^3.9.0"}},
                       "org.base":{"version":"3.10.6","dependencies":{"org.avatar":"^3.9.0"}}}}
            """);
        Write("Assets/Local/Local.asmdef", """
            {"name":"Local","versionDefines":[
              {"name":"org.direct","expression":"[1.1.0]","define":"DIRECT"},
              {"name":"org.fixed","expression":"2","define":"FIXED"},
              {"name":"org.indirect","expression":"[2.1,3)","define":"INDIRECT"},
              {"name":"org.avatar","expression":"","define":"PRESENT"},
              {"name":"org.base","expression":"3.10.6-beta.1","define":"BASE"},
              {"name":"org.optional","expression":"","define":"OPTIONAL"}],
             "defineConstraints":["PRESENT","INDIRECT || FALLBACK","!OPTIONAL"]}
            """);
        Write("Assets/Local/Lamp.cs", """
            #if DIRECT && FIXED && INDIRECT && PRESENT && BASE && !OPTIONAL
            class Lamp : UnityEngine.MonoBehaviour {}
            #endif
            """);
        Write("Assets/Other.cs", """
            #if DIRECT || FIXED || INDIRECT || PRESENT || BASE
            class Leak : UnityEngine.MonoBehaviour {}
            #endif
            """);
        Write("Assets/Extra/Local.asmref", """{"reference":"Local"}""");
        Write("Assets/Extra/Speaker.cs", """
            #if BASE
            class Speaker : UnityEngine.MonoBehaviour {}
            #endif
            """);
        var result = MonoBehaviourAnalyzer.AnalyzeProject(root);
        Assert.Equal(new[] { "Lamp", "Speaker" }, result.Components.Select(c => c.Name));
        Assert.Equal(5, result.Environment.Packages.Length);
        Assert.Contains(result.Environment.Dependencies, d => d.Owner == "org.avatar" && d.Name == "org.base");
        Assert.DoesNotContain(result.Issues, i => i.Code == "UnresolvedPackage");
        Assert.Contains(result.Issues, i => i.Code == "PackageRequirementMismatch");
    }

    [Fact]
    public void PrefersInstalledVersionAndNeverTreatsRangesAsInstalled()
    {
        Write("Packages/vpm-manifest.json", """
            {"dependencies":{"org.unknown":{"version":">=1.0.0"}},
             "locked":{"org.selected":{"version":"1.0.0"}}}
            """);
        Write("Packages/Folder/package.json", """
            {"name":"org.selected","version":"2.3.1-beta.12+build","dependencies":{"org.missing":"1.0.0"},
             "vpmDependencies":{"org.optional":"^2.0.0"}}
            """);
        Write("Assets/Test.asmdef", """
            {"name":"Test","defineConstraints":["SELECTED","!STALE","!UNKNOWN","!MISSING"],
             "versionDefines":[
              {"name":"org.selected","expression":"[2.3.1-beta.9,2.3.1)","define":"SELECTED"},
              {"name":"org.selected","expression":"(,2.0)","define":"STALE"},
              {"name":"org.unknown","expression":"1.0.0","define":"UNKNOWN"},
              {"name":"org.missing","expression":"","define":"MISSING"}]}
            """);
        Write("Assets/Unit.cs", "class Unit : UnityEngine.MonoBehaviour {}");
        var result = MonoBehaviourAnalyzer.AnalyzeProject(root);
        Assert.Single(result.Components);
        Assert.Equal(PackageSource.Embedded, Assert.Single(result.Environment.Packages).Source);
        Assert.Contains(result.Issues, i => i.Code == "PackageLockMismatch");
        Assert.Equal(3, result.Issues.Count(i => i.Code == "UnresolvedPackage"));
    }

    [Theory]
    [InlineData("[1.2.3]", true)]
    [InlineData("1.2.4", false)]
    [InlineData("1.2", true)]
    [InlineData("(1.2.3,)", false)]
    [InlineData("(,1.2.3]", true)]
    [InlineData("[1,1.2.3)", false)]
    [InlineData("[1.2.3,2.0.0-a)", true)]
    [InlineData("", true)]
    public void AppliesBoundaries(string expression, bool enabled)
    {
        Write("Packages/example/package.json", """{"name":"org.demo","version":"1.2.3"}""");
        Write("Assets/Example.asmdef", $$$"""
            {"name":"Example","defineConstraints":["ACTIVE"],
             "versionDefines":[{"name":"org.demo","expression":"{{{expression}}}","define":"ACTIVE"}]}
            """);
        var result = MonoBehaviourAnalyzer.AnalyzeProject(root);
        Assert.Equal(enabled, result.Environment.Assemblies.Single(a => a.Assembly == "Example").Enabled);
        Assert.Empty(result.Issues);
    }

    [Theory]
    [InlineData("2022.3.18f1", false)]
    [InlineData("6000.0.67b12", false)]
    [InlineData("6000.0.67f1", true)]
    [InlineData("6000.0.67c1", true)]
    [InlineData("6000.0.67p2", true)]
    [InlineData("6000.1.0a1", false)]
    public void UsesEditorReleaseAndSelectedPlayerSettings(string version, bool selected)
    {
        Write("ProjectSettings/ProjectVersion.txt", "m_EditorVersion: " + version);
        Write("ProjectSettings/ProjectSettings.asset", """
            %YAML 1.1
            %TAG !u! tag:unity3d.com,2011:
            --- !u!129 &1
            PlayerSettings:
              scriptingDefineSymbols:
                Standalone: DESKTOP_ONLY
                Android: 'FEATURE_A;FEATURE_B'
            """);
        Write("Assets/Test.asmdef", """
            {"name":"Test","versionDefines":[{"name":"Unity","expression":"[6000.0.67f1,6000.1)","define":"READY"}]}
            """);
        Write("Assets/Feature.cs", """
            #if UNITY_2022_3_OR_NEWER && UNITY_6000_0 && UNITY_EDITOR && UNITY_ANDROID && FEATURE_A && FEATURE_B && !DESKTOP_ONLY && READY
            class Feature : UnityEngine.MonoBehaviour {}
            #endif
            """);
        var result = MonoBehaviourAnalyzer.AnalyzeProject(root, new() { EditorTarget = "Android" });
        Assert.Equal(selected, result.Components.Length != 0);
        Assert.Contains("FEATURE_A", result.Environment.GlobalDefines);
        Assert.DoesNotContain("DESKTOP_ONLY", result.Environment.GlobalDefines);
        Assert.Empty(MonoBehaviourAnalyzer.AnalyzeProject(root, new() { Platform = "Android" }).Components);
    }

    [Fact]
    public void HandlesInvalidInputAndUnversionedLocksConservatively()
    {
        Write("Packages/manifest.json", "{");
        Write("Packages/packages-lock.json", """
            {"dependencies":{"org.git":{"version":"https://example.invalid/Secret.git"},"org.ok":{"version":"1.0.0"}}}
            """);
        Write("Assets/Flags.asmdef", """
            {"name":"Flags","versionDefines":[
              {"name":"org.git","expression":"","define":"PRESENT"},
              {"name":"org.git","expression":"1.0","define":"UNVERIFIED"},
              {"name":"org.ok","expression":"[invalid]","define":"BAD"}]}
            """);
        var result = MonoBehaviourAnalyzer.AnalyzeProject(root);
        Assert.Equal(new[] { "PRESENT" }, result.Environment.Assemblies.Single(a => a.Assembly == "Flags").VersionDefines);
        Assert.Contains(result.Issues, i => i.Code == "InvalidPackageManifest");
        Assert.Contains(result.Issues, i => i.Code == "UnknownPackageVersion");
        Assert.Contains(result.Issues, i => i.Code == "InvalidVersionExpression");
        Assert.DoesNotContain("Secret", System.Text.Json.JsonSerializer.Serialize(result));
    }

    [Fact]
    public void SupportsLegacySettingsAndManualDefinesWithoutCrossTargetLeakage()
    {
        Write("ProjectSettings/ProjectSettings.asset", """
            PlayerSettings:
              scriptingDefineSymbols:
                1: LEGACY_DESKTOP
                7: LEGACY_ANDROID
            """);
        Write("ProjectSettings/ProjectVersion.txt", "m_EditorVersion: 2019.4.31f1");
        Write("Assets/Old.cs", """
            #if LEGACY_DESKTOP && !LEGACY_ANDROID && EXTRA && UNITY_2019_4_31 && UNITY_2018_4_OR_NEWER && !UNITY_2022_3_OR_NEWER
            class Old : UnityEngine.MonoBehaviour {}
            #endif
            """);
        Assert.Single(MonoBehaviourAnalyzer.AnalyzeProject(root, new() { Defines = ["EXTRA"] }).Components);
        Assert.Empty(MonoBehaviourAnalyzer.AnalyzeProject(root, new() { EditorTarget = "Android", Defines = ["EXTRA"] }).Components);
    }

    [Fact]
    public void RejectsAmbiguousVersionsAndDoesNotFollowManifestPaths()
    {
        Write("Packages/A/package.json", """{"name":"org.test","version":"1.0.0"}""");
        Write("Packages/B/package.json", """{"name":"org.test","version":"2.0.0"}""");
        Write("Packages/manifest.json", """{"dependencies":{"org.external":"file:../Outside"}}""");
        Write("Outside/package.json", """{"name":"org.external","version":"1.0.0"}""");
        Write("Assets/Test.asmdef", """
            {"name":"Test","versionDefines":[
              {"name":"org.test","expression":"1","define":"AMBIGUOUS"},
              {"name":"org.external","expression":"","define":"OUTSIDE"}]}
            """);
        var result = MonoBehaviourAnalyzer.AnalyzeProject(root);
        Assert.Empty(result.Environment.Assemblies.Single(a => a.Assembly == "Test").VersionDefines);
        Assert.Contains(result.Issues, i => i.Code == "AmbiguousPackageVersion");
        Assert.Contains(result.Issues, i => i.Code == "UnresolvedPackage");
    }
}
