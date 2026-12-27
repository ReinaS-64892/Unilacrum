// SPDX-License-Identifier: AGPL-3.0-or-later
namespace Unilacrum.Analysis;

public sealed record AnalysisOptions
{
    public IReadOnlyList<string> ExternalDlls { get; init; } = [];
    public IReadOnlyList<string> DllSearchDirectories { get; init; } = [];
    public bool IncludeVrchatSdk { get; init; }
    public IReadOnlyList<string> Defines { get; init; } = [];
    public string EditorTarget { get; init; } = "Standalone";
    public string Platform { get; init; } = "Editor";
}

public enum Origin { Source, Metadata }
public enum Shape { Value, Array, List }
public enum FieldKind { Primitive, Enum, Struct, Class, EngineValue, ObjectReference, ManagedReference, Unknown }
public enum TypeRole { MonoBehaviour, Enum, Struct, Class }
public sealed record FieldSchema(string Name, string DeclaringType, string Type, string? TypeAssembly,
    Shape Shape, FieldKind Kind, bool IsPublic, string[] FormerNames);
public sealed record TypeSchema(string Assembly, string Name, TypeRole Role, Origin Origin, string? Path,
    string? Guid, string[] Bases, FieldSchema[] Fields, IReadOnlyDictionary<string, string> EnumValues)
{
    public bool UniqueSourceCandidate { get; init; }
}
public sealed record AnalysisIssue(string Code, string? Location, int Count = 1);
public sealed record AnalysisResult(TypeSchema[] Components, TypeSchema[] DataTypes, AnalysisIssue[] Issues)
{
    public PluginInfo[] Plugins { get; init; } = [];
    public CompilationEnvironment Environment { get; init; } = new([], [], [], []);
}

public enum PackageSource { Manifest, UpmLock, VpmLock, Embedded }
public sealed record PackageVersion(string Name, string? Version, PackageSource Source);
public sealed record PackageDependency(string Owner, string Name, string Requirement);
public sealed record AssemblyConditions(string Assembly, bool Enabled, string[] VersionDefines);
public sealed record CompilationEnvironment(PackageVersion[] Packages, PackageDependency[] Dependencies,
    string[] GlobalDefines, AssemblyConditions[] Assemblies);

public enum PluginSource { Explicit, VrchatSdk, Dependency }
public sealed record PluginInfo(string Path, string Assembly, string Version, PluginSource Source,
    string[] References, string[] Unresolved);
