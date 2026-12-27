// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Unilacrum.Analysis;

internal sealed class SchemaExtractor(ProjectFiles project, IReadOnlyDictionary<string, ExternalAssembly> plugins)
{
    private readonly List<TypeSchema> components = [];
    private readonly List<TypeSchema> dataTypes = [];
    private readonly Queue<(INamedTypeSymbol Type, ImmutableHashSet<(string, string)> Ancestors)> pending = new();
    private readonly HashSet<(string Assembly, string Name)> queued = [];
    private readonly Dictionary<string, string?> guids = [];

    private static string Display(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
    private static string Name(INamedTypeSymbol type) => type.ContainingType is { } parent
        ? Name(parent) + "+" + type.MetadataName
        : (type.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() + "." : "") + type.MetadataName;

    private static IEnumerable<INamedTypeSymbol> Hierarchy(INamedTypeSymbol? type)
    {
        var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        while (type != null && seen.Add(type.OriginalDefinition))
        {
            yield return type;
            type = type.BaseType;
        }
    }

    private static IEnumerable<INamedTypeSymbol> Types(INamespaceOrTypeSymbol parent)
    {
        foreach (var member in parent.GetMembers().OfType<INamespaceOrTypeSymbol>())
        {
            if (member is INamedTypeSymbol type) yield return type;
            foreach (var nested in Types(member)) yield return nested;
        }
    }

    public void Visit(IAssemblySymbol assembly)
    {
        foreach (var type in Types(assembly.GlobalNamespace))
        {
            if (type.TypeKind != TypeKind.Class || type.IsStatic || type.IsImplicitlyDeclared) continue;
            var bases = Hierarchy(type.BaseType).ToArray();
            if (bases.Any(t => Name(t) == "UnityEngine.MonoBehaviour"))
            {
                if (!type.IsAbstract && !type.IsGenericType) components.Add(Describe(type, TypeRole.MonoBehaviour, []));
            }
            else if (bases.Any(b => b.TypeKind == TypeKind.Error))
                project.Issues.Add(new("UnknownBase", Name(type)));
        }
    }

    private TypeSchema Describe(INamedTypeSymbol type, TypeRole role, ImmutableHashSet<(string, string)> ancestors)
    {
        var assembly = type.ContainingAssembly.Name;
        var dll = plugins.GetValueOrDefault(assembly);
        var path = dll?.Path ?? type.DeclaringSyntaxReferences.Select(s => s.SyntaxTree.FilePath)
            .OrderByDescending(p => Path.GetFileNameWithoutExtension(p) == type.Name).FirstOrDefault();
        if (path != null && !guids.ContainsKey(path)) guids.Add(path, project.Guid(path));
        var fields = new List<FieldSchema>();
        var constants = new Dictionary<string, string>();
        var hierarchy = Hierarchy(type).TakeWhile(t => Name(t) is not
            ("UnityEngine.MonoBehaviour" or "UnityEngine.ScriptableObject" or "System.Object" or "System.ValueType" or "System.Enum")).ToArray();
        foreach (var owner in hierarchy.Reverse())
        {
            foreach (var field in owner.GetMembers().OfType<IFieldSymbol>())
            {
                if (role == TypeRole.Enum && field.HasConstantValue)
                    constants[field.Name] = Convert.ToString(field.ConstantValue, CultureInfo.InvariantCulture)!;
                else if (DescribeField(field, ancestors) is { } schema)
                    fields.Add(schema);
            }
        }
        foreach (var collision in fields.GroupBy(f => f.Name).Where(g => g.Count() > 1))
            project.Issues.Add(new("DuplicateFieldName", Name(type) + "." + collision.Key));
        return new(assembly, type.IsGenericType ? Display(type) : Name(type), role,
            dll == null ? Origin.Source : Origin.Metadata, path, path == null ? null : guids[path],
            Hierarchy(type.BaseType).Select(Display).ToArray(), fields.ToArray(), constants)
        {
            UniqueSourceCandidate = role == TypeRole.MonoBehaviour && dll == null &&
                Path.GetFileNameWithoutExtension(path) != type.Name && IsSingleSourceClass(type)
        };
    }

    // Count declarations before filtering for concrete behaviours. An ordinary
    // helper class may be the type returned by MonoScript.GetClass().
    private static bool IsSingleSourceClass(INamedTypeSymbol type)
    {
        if (type.ContainingType != null || type.DeclaringSyntaxReferences.Length != 1 ||
            type.DeclaringSyntaxReferences[0].GetSyntax() is not ClassDeclarationSyntax declaration ||
            declaration.Modifiers.Any(SyntaxKind.PartialKeyword) || declaration.Modifiers.Any(SyntaxKind.FileKeyword))
            return false;

        var root = declaration.SyntaxTree.GetRoot();
        if (root.ContainsDiagnostics) return false;
        // Nested declarations (for example a component's own enum) are
        // not separate top-level script candidates.
        var declarations = root.DescendantNodes(n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax);
        int namespaces = 0;
        foreach (var node in declarations)
        {
            if (node is BaseNamespaceDeclarationSyntax && ++namespaces > 1) return false;
            if (node is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax && node.Span != declaration.Span)
                return false;
        }

        // Inactive branches can still contain competing namespaces.
        return !root.DescendantTrivia().Where(t => t.IsKind(SyntaxKind.DisabledTextTrivia))
            .Any(t => SyntaxFactory.ParseTokens(t.ToString()).Any(token => token.IsKind(SyntaxKind.NamespaceKeyword)));
    }

    private FieldSchema? DescribeField(IFieldSymbol field, ImmutableHashSet<(string, string)> ancestors)
    {
        if (field.IsStatic || field.IsConst || field.IsReadOnly || field.IsFixedSizeBuffer) return null;
        var attributes = field.GetAttributes();
        bool Has(string name) => attributes.Any(a => a.AttributeClass != null && Name(a.AttributeClass) == name);
        if (Has("System.NonSerializedAttribute") ||
            plugins.GetValueOrDefault(field.ContainingAssembly.Name)?.NonSerialized.Contains(field.MetadataToken) == true)
            return null;
        bool exposed = field.DeclaredAccessibility == Accessibility.Public;
        bool managed = Has("UnityEngine.SerializeReference");
        if (!exposed && !managed && !Has("UnityEngine.SerializeField")) return null;
        var value = field.Type;
        var shape = Shape.Value;
        if (value is IArrayTypeSymbol array)
        {
            if (array.Rank != 1) return null;
            value = array.ElementType;
            shape = Shape.Array;
        }
        else if (value is INamedTypeSymbol named && Name(named) == "System.Collections.Generic.List`1")
        {
            value = named.TypeArguments[0];
            shape = Shape.List;
        }
        if (value is not INamedTypeSymbol element || Name(element) is "System.Collections.Generic.List`1" or
            "System.Collections.Generic.Dictionary`2") return null;
        var kind = Classify(element, managed);
        if (kind == null) return null;
        if (kind == FieldKind.Unknown) project.Issues.Add(new("UnknownFieldType", field.ToDisplayString()));
        if (kind is FieldKind.Class or FieldKind.Struct or FieldKind.Enum ||
            (kind == FieldKind.ManagedReference && element.IsSerializable && element.SpecialType == SpecialType.None))
        {
            // Avoid infinitely expanding recursively constructed generic types.
            var definition = (element.ContainingAssembly.Name, Name(element.OriginalDefinition));
            var key = (element.ContainingAssembly.Name, Display(element));
            if (!queued.Contains(key) && ancestors.Contains(definition))
                project.Issues.Add(new("RecursiveGenericType", field.ToDisplayString()));
            else if (queued.Add(key))
                pending.Enqueue((element, ancestors.Add(definition)));
        }
        var former = plugins.GetValueOrDefault(field.ContainingAssembly.Name)?.FormerNames
            .GetValueOrDefault(field.MetadataToken)?.ToArray() ?? attributes.Where(a => a.AttributeClass != null &&
                Name(a.AttributeClass) == "UnityEngine.Serialization.FormerlySerializedAsAttribute" &&
                a.ConstructorArguments.Length == 1 && a.ConstructorArguments[0].Value is string)
            .Select(a => (string)a.ConstructorArguments[0].Value!).ToArray();
        return new(field.Name, Display(field.ContainingType), Display(element), element.ContainingAssembly?.Name,
            shape, kind.Value, exposed, former);
    }

    private static FieldKind? Classify(INamedTypeSymbol type, bool managed)
    {
        if (type.ContainingNamespace?.ToDisplayString() == "UnityEngine")
        {
            if (MonoBehaviourAnalyzer.Values.Contains(type.Name)) return managed ? null : FieldKind.EngineValue;
            if (MonoBehaviourAnalyzer.ObjectTypes.Contains(type.Name)) return managed ? null : FieldKind.ObjectReference;
        }
        // With an absent dependency Roslyn can bind External.Nested? as
        // Nullable<error>. Do not silently discard a potentially serializable field.
        if (type.TypeKind == TypeKind.Error ||
            (type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
             type.TypeArguments[0].TypeKind == TypeKind.Error)) return FieldKind.Unknown;
        if (Hierarchy(type).Any(t => Name(t) == "UnityEngine.Object"))
            return managed ? null : FieldKind.ObjectReference;
        if (managed)
            return type.TypeKind is TypeKind.Class or TypeKind.Interface && type.SpecialType != SpecialType.System_String
                ? FieldKind.ManagedReference : null;
        if (type.SpecialType is >= SpecialType.System_Boolean and <= SpecialType.System_UInt64 or
            SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_String)
            return FieldKind.Primitive;
        if (type.TypeKind == TypeKind.Enum)
            return type.EnumUnderlyingType?.SpecialType is SpecialType.System_Int64 or SpecialType.System_UInt64
                ? null : FieldKind.Enum;
        if (!type.IsSerializable || type.IsAbstract || type.IsRefLikeType ||
            type.ContainingAssembly.Name is "System.Private.CoreLib" or "mscorlib") return null;
        return type.TypeKind switch
        {
            TypeKind.Struct => FieldKind.Struct,
            TypeKind.Class => FieldKind.Class,
            _ => null
        };
    }

    public AnalysisResult Finish()
    {
        while (pending.TryDequeue(out var item))
            dataTypes.Add(Describe(item.Type, item.Type.TypeKind switch
            {
                TypeKind.Enum => TypeRole.Enum, TypeKind.Struct => TypeRole.Struct, _ => TypeRole.Class
            }, item.Ancestors));
        return new(components.OrderBy(t => t.Assembly).ThenBy(t => t.Name).ToArray(),
            dataTypes.OrderBy(t => t.Assembly).ThenBy(t => t.Name).ToArray(), project.Issues.ToArray());
    }
}
