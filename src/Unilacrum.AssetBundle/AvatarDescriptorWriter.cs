using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Field = Unilacrum.AssetBundle.TypeTree.PlayerField;
using Value = Unilacrum.SnapshotField;

namespace Unilacrum.AssetBundle
{
    // Pair captured values with known player fields once, before writing either
    // the MonoBehaviour or its TypeTree. Older packages store only a subset.
    internal sealed class AvatarScriptData
    {
        internal readonly Field[] Fields;
        internal readonly bool Enabled;
        internal readonly IReadOnlyDictionary<string, Value> Values;

        AvatarScriptData(string key, Dictionary<string, Value> values, IEnumerable<Field> schema)
        {
            Enabled = true;
            if (values.Remove("m_Enabled", out var enabled))
            {
                if (enabled.TypeName != "bool") throw new InvalidDataException($"Invalid m_Enabled in {key}.");
                Enabled = enabled.GetValue<bool>();
            }
            Values = values;
            Fields = schema.Where(field => values.ContainsKey(field.Name)).ToArray();
            if (Fields.Length != values.Count)
            {
                var extra = values.Keys.Except(Fields.Select(f => f.Name));
                throw new InvalidDataException($"Unsupported fields in {key}: {string.Join(", ", extra)}.");
            }
        }

        static void Add(Dictionary<string, Value> result, Value field)
        {
            if (!result.TryAdd(field.Name, field))
                throw new InvalidDataException($"Duplicate avatar field '{field.Name}'.");
        }

        static Dictionary<string, Value> Read(SceneNode root, string key, AvatarProfile.Script identity)
        {
            var result = new Dictionary<string, Value>(StringComparer.Ordinal);
            if (!root.Snapshots.TryGetValue(key, out var snapshot)) return result;
            if (snapshot.TypeName != identity.Name ||
                (snapshot.TypeNamespace.Length != 0 && snapshot.TypeNamespace != identity.Namespace) ||
                (snapshot.AssemblyName.Length != 0 && snapshot.AssemblyName != identity.Assembly))
                throw new InvalidDataException($"{key} snapshot does not match the profile script.");
            foreach (var field in snapshot.Fields) Add(result, field);
            return result;
        }

        internal static AvatarScriptData Pipeline(AvatarProfile profile, SceneNode root)
        {
            var fields = Read(root, "PipelineManager", profile.Pipeline);
            // An ID in a package can never select or override a destination.
            fields["blueprintId"] = Value.Scalar("blueprintId", "string", profile.BlueprintId);
            fields.TryAdd("assetBundleUnityVersion", Value.Scalar("assetBundleUnityVersion", "string",
                profile.BlueprintId.Length == 0 ? "" : PrefabPlan.Version));
            return new AvatarScriptData("PipelineManager", fields, ComponentLayout.PipelineFields());
        }

        internal static AvatarScriptData Descriptor(AvatarProfile profile, SceneNode root, PlaybackPlan playback)
        {
            var fields = Read(root, "AvatarDescriptor", profile.Descriptor);
            // Legacy packages kept expressions and layers next to the animator controller.
            if (playback.Settings is { } settings)
                foreach (var field in settings.Fields)
                {
                    if (field.Name == "controller") continue;
                    if (field.Name is not ("customExpressions" or "expressionsMenu" or "expressionParameters" or
                        "customizeAnimationLayers" or "baseAnimationLayers" or "specialAnimationLayers"))
                        throw new InvalidDataException($"Unexpected AvatarPlayback field {field.Name}.");
                    Add(fields, field);
                }

            // Keep the original defaults for the Beacon and older, partial captures.
            void Default(Value field) => fields.TryAdd(field.Name, field);
            var view = profile.ViewPosition;
            if (fields.TryGetValue("ViewPosition", out var point) && point.TypeName == "Vector3f" &&
                point.Value == null && !point.IsArray)
                fields[point.Name] = Value.Group(point.Name, "Vector3", point.Children);
            Default(Value.Group("ViewPosition", "Vector3", new[] {
                Value.Scalar("x", "float", view.X), Value.Scalar("y", "float", view.Y), Value.Scalar("z", "float", view.Z)
            }));
            Default(Value.Scalar("Name", "string", ""));
            Default(Value.Scalar("lipSync", "Enum", 0));
            Default(Value.Reference("lipSyncJawBone", "PPtr<$Transform>", ""));
            foreach (var name in new[] { "lipSyncJawClosed", "lipSyncJawOpen" })
                Default(Value.Group(name, "Quaternion", "xyzw".Select(axis =>
                    Value.Scalar(axis.ToString(), "float", axis == 'w' ? 1f : 0f))));
            Default(Value.Reference("VisemeSkinnedMesh", "PPtr<$SkinnedMeshRenderer>", ""));
            Default(Value.Scalar("MouthOpenBlendShapeName", "string", ""));
            Default(Value.Group("VisemeBlendShapes", "vector", Array.Empty<Value>(), "string"));
            Default(Value.Scalar("unityVersion", "string", ""));
            Default(Value.Scalar("sdkVersion", "string", ""));
            Default(Value.Group("networkIDs", "NetworkIDPair", Array.Empty<Value>(), "NetworkIDPair"));
            Default(Value.Scalar("autoFootsteps", "bool", true));
            Default(Value.Scalar("autoLocomotion", "bool", true));
            if (fields.TryGetValue("customExpressions", out var expressions))
            {
                if (expressions.GetValue<bool>() &&
                    (!fields.ContainsKey("expressionsMenu") || !fields.ContainsKey("expressionParameters")))
                    throw new InvalidDataException("Missing custom expression fields.");
                Default(Value.Reference("expressionsMenu", "PPtr<$VRCExpressionsMenu>", ""));
                Default(Value.Reference("expressionParameters", "PPtr<$VRCExpressionParameters>", ""));
            }
            if (fields.ContainsKey("collider_head"))
                foreach (var field in ComponentLayout.DescriptorColliders())
                    if (!fields.ContainsKey(field.Name)) throw new InvalidDataException($"Missing {field.Name}.");

            bool custom = fields.TryGetValue("customizeAnimationLayers", out var flag) && flag.GetValue<bool>();
            void Layers(string name, params int[] types)
            {
                if (custom)
                {
                    if (!fields.TryGetValue(name, out var layers) || layers.Children.Count != types.Length)
                        throw new InvalidDataException($"Invalid playable layer count in {name}.");
                    for (int i = 0; i < types.Length; i++)
                    {
                        var layer = layers.Children[i].Children;
                        if (layer.Count != 5 || layer[1].Name != "type" || layer[1].GetValue<long>() != types[i])
                            throw new InvalidDataException($"Incorrect playable layer order in {name}.");
                    }
                }
                else if (!fields.ContainsKey(name))
                {
                    var defaults = root.HumanoidAvatar == null ? Array.Empty<int>() : types;
                    Add(fields, Value.Group(name, "CustomAnimLayer", defaults.Select(type =>
                        Value.Group("data", "CustomAnimLayer", new[] {
                            Value.Scalar("isEnabled", "bool", false), Value.Scalar("type", "Enum", type),
                            Value.Reference("animatorController", "PPtr<$RuntimeAnimatorController>", ""),
                            Value.Reference("mask", "PPtr<$AvatarMask>", ""), Value.Scalar("isDefault", "bool", true)
                        })), "CustomAnimLayer"));
                }
            }
            Layers("baseAnimationLayers", root.HumanoidAvatar == null ? new[] { 0, 4, 5 } : new[] { 0, 2, 3, 4, 5 });
            Layers("specialAnimationLayers", 6, 7, 8);
            return new AvatarScriptData("AvatarDescriptor", fields, ComponentLayout.DescriptorFields());
        }

        internal void Write(BinaryWriter writer, PrefabPlan plan)
        {
            long Resolve(Value field) => field.TypeName switch
            {
                "PPtr<$VRCExpressionsMenu>" => plan.Playback.Link(field, "$VRCExpressionsMenu"),
                "PPtr<$VRCExpressionParameters>" => plan.Playback.Link(field, "$VRCExpressionParameters"),
                "PPtr<$AvatarMask>" => plan.Playback.Link(field, "$AvatarMask"),
                _ => plan.Components.Resolve(plan, field)
            };
            foreach (var field in Fields) field.Encode(writer, Values[field.Name], Resolve);
        }
    }
}
