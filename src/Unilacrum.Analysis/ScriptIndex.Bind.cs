// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum.Behaviours;

namespace Unilacrum.Analysis;

public sealed partial class ScriptIndex
{
    private readonly ILookup<(string Assembly, string Name), TypeSchema> dataTypes;
    private static string TypeKey(string name) => name.TrimEnd('?').Replace('+', '.');

    // Only attach resolved, referenced schemas. Keep definitions carried by an existing
    // package intact, including unknown fields written by a future version.
    public int Bind(SceneDocument scene)
    {
        var seen = new HashSet<(string, long)>();
        int added = 0;
        foreach (var instance in scene.MonoBehaviours)
        {
            if (instance.Resolved || instance.Script is not { Guid: string guid, IsLocal: false, IsNull: false } script ||
                !seen.Add((guid.ToLowerInvariant(), script.FileId))) continue;
            if (Resolve(guid, script.FileId).Component is not { } component) continue;
            var schema = new BehaviourSchema { Guid = guid.ToLowerInvariant(), FileId = script.FileId };
            var visited = new HashSet<(string, string)>();
            var pending = new Queue<TypeSchema>();
            schema.Component = ConvertType(component);
            while (pending.TryDequeue(out var dataType)) schema.DataTypes.Add(ConvertType(dataType));
            scene.RegisterBehaviourSchema(schema);
            added++;

            BehaviourType ConvertType(TypeSchema type)
            {
                var result = new BehaviourType { Name = type.Name, Assembly = type.Assembly };
                result.Bases.Add(type.Bases);
                foreach (var (key, value) in type.EnumValues) result.EnumValues.Add(key, value);
                foreach (var field in type.Fields)
                {
                    var member = new BehaviourMember
                    {
                        Name = field.Name, Type = field.Type, TypeAssembly = field.TypeAssembly ?? "",
                        DeclaringType = field.DeclaringType, IsPublic = field.IsPublic,
                        Kind = Enum.Parse<BehaviourKind>(field.Kind.ToString()),
                        Shape = Enum.Parse<BehaviourShape>(field.Shape.ToString())
                    };
                    member.FormerNames.Add(field.FormerNames);
                    result.Fields.Add(member);
                    if (field.Kind is not (FieldKind.Class or FieldKind.Struct or FieldKind.Enum or FieldKind.ManagedReference))
                        continue;
                    var key = (member.TypeAssembly, TypeKey(field.Type));
                    var matches = dataTypes[key].Take(2).ToArray();
                    if (matches.Length != 1) continue;
                    // Roslyn uses dots in display strings and '+' in metadata for nested types.
                    member.Type = matches[0].Name;
                    if (visited.Add(key)) pending.Enqueue(matches[0]);
                }
                return result;
            }
        }
        return added;
    }
}
