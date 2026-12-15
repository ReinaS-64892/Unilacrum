namespace Unilacrum.Analysis;

public sealed record AnalysisOptions
{
    public IReadOnlyList<string> ExternalDlls { get; init; } = [];
    public IReadOnlyList<string> Defines { get; init; } = [];
    public string Platform { get; init; } = "Editor";
}

public enum Origin { Source, Metadata }
public enum Shape { Value, Array, List }
public enum FieldKind { Primitive, Enum, Struct, Class, EngineValue, ObjectReference, ManagedReference, Unknown }
public enum TypeRole { MonoBehaviour, Enum, Struct, Class }
public sealed record FieldSchema(string Name, string DeclaringType, string Type, string? TypeAssembly,
    Shape Shape, FieldKind Kind, bool IsPublic, string[] FormerNames);
public sealed record TypeSchema(string Assembly, string Name, TypeRole Role, Origin Origin, string? Path,
    string? Guid, string[] Bases, FieldSchema[] Fields, IReadOnlyDictionary<string, string> EnumValues);
public sealed record AnalysisIssue(string Code, string? Location, int Count = 1);
public sealed record AnalysisResult(TypeSchema[] Components, TypeSchema[] DataTypes, AnalysisIssue[] Issues);
