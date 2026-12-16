using System.Globalization;
using Microsoft.CodeAnalysis.CSharp;

namespace Unilacrum.Analysis;

public sealed record GeneratedExtension(string Source, string[] UnsupportedFields);

public sealed partial class ScriptIndex
{
    public IReadOnlyDictionary<string, GeneratedExtension> GenerateAssemblyExtensions(string assembly)
    {
        var result = new SortedDictionary<string, GeneratedExtension>(StringComparer.OrdinalIgnoreCase);
        var keys = types.Where(g => g.Any(c => c.Origin == Origin.Source && c.Assembly == assembly))
            .Select(g => (g.Key.ToLowerInvariant(), 11500000L))
            .Concat(bindings.Select(g => g.Key)).Concat(identifiers.Select(g => g.Key)).Distinct();
        foreach (var (guid, fileId) in keys)
        {
            var type = Resolve(guid, fileId).Component;
            if (type == null || type.Assembly != assembly) continue;
            var alias = type.Name.Split('.', '+').Last();
            if (!result.TryAdd(alias, GenerateExtension(guid, fileId, alias)))
                throw new InvalidOperationException($"Duplicate short name {alias}. Use GenerateExtension with explicit aliases.");
        }
        return result;
    }

    // Generate from the resolved script identity. Never emit arbitrary type expressions from metadata.
    public GeneratedExtension GenerateExtension(string guid, long fileId, string alias)
    {
        if (!Guid.TryParseExact(guid, "N", out var id) || id == Guid.Empty || fileId == 0)
            throw new ArgumentException("Invalid script identity.");
        if (!Identifier(alias)) throw new ArgumentException("Invalid extension name.");
        var component = Resolve(guid, fileId).Component ?? throw new InvalidOperationException("Unresolved script.");
        var parameters = new List<string> { "this SceneNode __owner" };
        var writes = new List<string>();
        var enums = new List<string>();
        var skipped = new List<string>();
        foreach (var group in component.Fields.GroupBy(f => f.Name))
        {
            var f = group.First();
            if (group.Count() != 1 || !Identifier(f.Name) || f.Name.StartsWith("__", StringComparison.Ordinal)
                || f.Name is "ComponentValue" or "CultureInfo" or "m_GameObject" or "m_Script" or "m_Name" or "m_Enabled" or "m_EditorClassIdentifier"
                || f.Shape != Shape.Value || !Add(f))
                skipped.Add(f.Name);
        }

        bool Add(FieldSchema f)
        {
            string arg = "@" + f.Name;
            string type = f.Type;
            string expression;
            switch (f.Kind, f.Type)
            {
                case (FieldKind.Primitive, "bool"):
                    expression = $"ComponentValue.Text({arg}.Value ? \"1\" : \"0\")";
                    break;
                case (FieldKind.Primitive, "string"):
                    expression = $"ComponentValue.Text({arg})";
                    break;
                case (FieldKind.Primitive, "int" or "uint" or "long" or "ulong" or "short" or "ushort" or "byte" or "sbyte" or "float" or "double"):
                    expression = $"ComponentValue.Text({arg}.Value.ToString(CultureInfo.InvariantCulture))";
                    break;
                case (FieldKind.ObjectReference, "UnityEngine.Transform" or "UnityEngine.GameObject"):
                    type = "SceneNode";
                    expression = arg + (f.Type.EndsWith(".Transform", StringComparison.Ordinal) ? ".TransformReference" : ".GameObjectReference");
                    break;
                case (FieldKind.Enum, _):
                    var matches = dataTypes[(f.TypeAssembly ?? "", TypeKey(f.Type))].ToArray();
                    if (matches.Length != 1 || matches[0].EnumValues.Count == 0) return false;
                    type = "Values_" + f.Name;
                    var members = new List<string>();
                    foreach (var (key, literal) in matches[0].EnumValues)
                    {
                        if (!Identifier(key) || key == type || !long.TryParse(literal, NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out long number)) return false;
                        members.Add($"@{key} = {number.ToString(CultureInfo.InvariantCulture)}");
                    }
                    enums.Add($"public enum {type} : long {{ {string.Join(", ", members)} }}");
                    expression = $"ComponentValue.Text(((long){arg}.Value).ToString(CultureInfo.InvariantCulture))";
                    break;
                default: return false;
            }
            parameters.Add($"{type}? {arg} = null");
            writes.Add($"if ({arg} != null) __fields.Add((\"{f.Name}\", {expression}));");
            return true;
        }

        return new($$"""
            #nullable enable
            using System.Collections.Generic;
            using System.Globalization;
            using Unilacrum;
            namespace Unilacrum.Generated
            {
                public static class {{alias}}Extensions
                {
                    {{string.Join("\n        ", enums)}}
                    public static SceneComponent Add{{alias}}({{string.Join(", ", parameters)}})
                    {
                        var __fields = new List<(string, ComponentValue)>();
                        {{string.Join("\n            ", writes)}}
                        return __owner.AddMonoBehaviour("{{id:N}}", {{fileId.ToString(CultureInfo.InvariantCulture)}}L, __fields.ToArray());
                    }
                }
            }
            """, skipped.ToArray());
    }

    static bool Identifier(string value) => value.Length > 0 && value.All(c => char.IsLetterOrDigit(c) || c == '_')
        && SyntaxFacts.IsValidIdentifier(value);
}
