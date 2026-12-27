// SPDX-License-Identifier: AGPL-3.0-or-later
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
        var writes = new List<string>();
        var enums = new List<string>();
        var skipped = new List<string>();
        foreach (var group in component.Fields.GroupBy(f => f.Name))
        {
            var f = group.First();
            if (group.Count() != 1 || !Identifier(f.Name) || f.Name.StartsWith("__", StringComparison.Ordinal)
                || f.Name == alias || f.Name is "Component" or "Read" or "ReadNode" or "Write" or "ComponentValue" or "CultureInfo" or "m_GameObject" or "m_Script" or "m_Name" or "m_Enabled" or "m_EditorClassIdentifier"
                || f.Shape != Shape.Value || !Add(f))
                skipped.Add(f.Name);
        }

        bool Add(FieldSchema f)
        {
            string arg = "value";
            string key = SymbolDisplay.FormatLiteral(f.Name, true);
            string read = $"Read({key})";
            string type = f.Type;
            string expression;
            switch (f.Kind, f.Type)
            {
                case (FieldKind.Primitive, "bool"):
                    read = $"{read} is string raw ? raw != \"0\" : (bool?)null";
                    expression = $"ComponentValue.Text({arg}.Value ? \"1\" : \"0\")";
                    break;
                case (FieldKind.Primitive, "string"):
                    expression = $"ComponentValue.Text({arg})";
                    break;
                case (FieldKind.Primitive, "int" or "uint" or "long" or "ulong" or "short" or "ushort" or "byte" or "sbyte" or "float" or "double"):
                    read = $"{read} is string raw ? {type}.Parse(raw, CultureInfo.InvariantCulture) : ({type}?)null";
                    expression = $"ComponentValue.Text({arg}.Value.ToString(CultureInfo.InvariantCulture))";
                    break;
                case (FieldKind.ObjectReference, "UnityEngine.Transform" or "UnityEngine.GameObject"):
                    type = "SceneNode";
                    read = $"ReadNode({key}, {(f.Type == "UnityEngine.Transform" ? "true" : "false")})";
                    expression = arg + (f.Type.EndsWith(".Transform", StringComparison.Ordinal) ? ".TransformReference" : ".GameObjectReference");
                    break;
                case (FieldKind.Enum, _):
                    var matches = dataTypes[(f.TypeAssembly ?? "", TypeKey(f.Type))].ToArray();
                    if (matches.Length != 1 || matches[0].EnumValues.Count == 0) return false;
                    type = "Values_" + f.Name;
                    if (type == alias || component.Fields.Any(other => other.Name == type)) return false;
                    read = $"{read} is string raw ? ({type})long.Parse(raw, CultureInfo.InvariantCulture) : ({type}?)null";
                    var members = new List<string>();
                    foreach (var (memberName, literal) in matches[0].EnumValues)
                    {
                        if (!Identifier(memberName) || memberName == type || !long.TryParse(literal, NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out long number)) return false;
                        members.Add($"@{memberName} = {number.ToString(CultureInfo.InvariantCulture)}");
                    }
                    enums.Add($"public enum {type} : long {{ {string.Join(", ", members)} }}");
                    expression = $"ComponentValue.Text(((long){arg}.Value).ToString(CultureInfo.InvariantCulture))";
                    break;
                default: return false;
            }
            var empty = type == "SceneNode" ? "ComponentValue.Reference(0)" : "null";
            writes.Add($$"""
                public {{type}}? @{{f.Name}}
                {
                    get => {{read}};
                    set => Write({{key}}, value == null ? {{empty}} : {{expression}});
                }
                """);
            return true;
        }

        return new($$"""
            #nullable enable
            using System.Globalization;
            using Unilacrum;
            namespace Unilacrum.Generated
            {
                public sealed class @{{alias}} : global::Unilacrum.ScriptComponent
                {
                    public @{{alias}}() : base("{{id:N}}", {{fileId.ToString(CultureInfo.InvariantCulture)}}L) { }
                    {{string.Join("\n        ", enums)}}
                    {{string.Join("\n", writes).Replace("\n", "\n        ")}}
                }
            }
            """, skipped.ToArray());
    }

    static bool Identifier(string value) => value.Length > 0 && value.All(c => char.IsLetterOrDigit(c) || c == '_')
        && SyntaxFacts.IsValidIdentifier(value);
}
