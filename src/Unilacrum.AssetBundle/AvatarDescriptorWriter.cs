// SPDX-License-Identifier: AGPL-3.0-or-later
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
        readonly string owner;
        internal readonly Field[] Fields;
        internal readonly bool Enabled;
        internal readonly IReadOnlyDictionary<string, Value> Values;

        AvatarScriptData(string key, Dictionary<string, Value> values, IEnumerable<Field> schema)
        {
            owner = key;
            Enabled = true;
            if (values.Remove("m_Enabled", out var enabled))
            {
                if (enabled.TypeName != "bool") throw new InvalidDataException($"Invalid m_Enabled in {key}.");
                Enabled = enabled.GetValue<bool>();
            }
            Values = values;
            Fields = schema.ToArray();
            foreach (var field in Fields)
                if (!values.ContainsKey(field.Name))
                    throw new InvalidDataException($"Missing {key} field '{field.Name}'.");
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
            void Default(string name, string type, object value)
            {
                if (!fields.ContainsKey(name)) fields.Add(name, Value.Scalar(name, type, value));
            }
            Default("launchedFromSDKPipeline", "bool", false);
            Default("completedSDKPipeline", "bool", false);
            Default("blueprintId", "string", profile.BlueprintId);
            Default("contentType", "Enum", 0);
            Default("assetBundleUnityVersion", "string", profile.ContainerId.Length == 0 ? "" : PrefabPlan.Version);
            // Generic Beacon builds have status 2. Humanoid status depends on
            // the SDK build, so retain the initial 0 if it was never captured.
            Default("fallbackStatus", "Enum", root.GenericAvatar != null ? 2 : 0);

            // Even an explicitly empty ID belongs to the capture. Only a
            // missing field in a legacy package uses the profile default.
            if (profile.ContainerId.Length != 0)
            {
                var id = fields["blueprintId"];
                if (id.TypeName != "string" || id.IsReference)
                    throw new InvalidDataException("Expected a string blueprintId.");
                if (id.GetValue<string>() != profile.BlueprintId)
                    throw new InvalidDataException("Captured blueprintId does not match the requested build.");
            }
            return new AvatarScriptData("PipelineManager", fields, ComponentLayout.PipelineFields());
        }

        // Defaults observed on the SDK 3.11.0-beta.3 Beacon. Use the player
        // declaration for nested groups, null pointer types and empty arrays.
        static Value DescriptorDefault(Field field, string root)
        {
            string name = field.Name;
            string type = field.Source;
            if (field.Element != null)
                return Value.Group(name, type, Array.Empty<Value>(), field.Element.Source);
            if (field.Type.StartsWith("PPtr<", StringComparison.Ordinal))
                return Value.Reference(name, type, "");
            if (field.Members.Length != 0)
                return Value.Group(name, type, field.Members.Select(child => DescriptorDefault(child, root)));

            return type switch
            {
                "bool" => Value.Scalar(name, type, name is "ScaleIPD" or "autoFootsteps" or "autoLocomotion"
                    or "linked" or "isMirrored"),
                "Enum" => Value.Scalar(name, type, 0L),
                "string" => Value.Scalar(name, type, name switch
                {
                    "MouthOpenBlendShapeName" => "Facial_Blends.Jaw_Down",
                    "unityVersion" => PrefabPlan.Version,
                    "sdkVersion" => "3.11.0-beta.3",
                    _ => ""
                }),
                "float" => Value.Scalar(name, type, (root, name) switch
                {
                    ("portraitCameraRotationOffset", "y") => 1f,
                    ("portraitCameraRotationOffset", "w") => -4.371139e-8f,
                    ("customEyeLookSettings", "confidence" or "excitement") => .5f,
                    ("customEyeLookSettings", _) => 0f,
                    (_, "w") => 1f,
                    _ => 0f
                }),
                _ => throw new InvalidDataException($"Missing descriptor default for {type} {name}.")
            };
        }

        // Debug hashes describe the final base playable controllers. Each name
        // is relative to its layer, while the player hash includes the full
        // path. Keep duplicates across layers, and omit special pose layers.
        internal static Value? AnimationHashes(SceneNode root, Value layers)
        {
            var entries = new List<Value>();
            foreach (var playable in layers.Children)
            {
                string key = playable["animatorController"].GetValue<string>();
                if (key.Length == 0) continue;
                if (!root.Snapshots.TryGetValue(key, out var controller) || controller.TypeName != "AnimatorController")
                    return null; // Do not replace a capture with an incomplete table.
                foreach (var layer in controller["layers"].Children)
                {
                    var machines = layer["machines"].Children.Select(m => m["path"].GetValue<string>()).ToArray();
                    // The SDK walks the state machine hierarchy. Its root can
                    // have a different name from the runtime controller layer.
                    var rootName = layer.Children.SingleOrDefault(f => f.Name == "rootMachineName")?.GetValue<string>();
                    foreach (var state in layer["states"].Children)
                    {
                        long owner = state["machine"].GetValue<long>();
                        if (owner < 0 || owner >= machines.Length)
                            throw new InvalidDataException("Invalid animator state machine index.");
                        string path = machines[owner] + "." + state["name"].GetValue<string>();
                        string prefix = machines[0] + ".";
                        if (!path.StartsWith(prefix, StringComparison.Ordinal))
                            throw new InvalidDataException("Animator state lies outside its root machine.");
                        string relative = path.Substring(prefix.Length);
                        string fullName = rootName == null ? path : rootName + "." + relative;
                        entries.Add(Value.Group("data", "DebugHash", new[] {
                            Value.Scalar("hash", "int", unchecked((int)AnimationWriter.Id(fullName))),
                            Value.Scalar("name", "string", relative)
                        }));
                    }
                }
            }
            return Value.Group("animationHashSet", "DebugHash", entries, "DebugHash");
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

            var view = profile.ViewPosition;
            if (fields.TryGetValue("ViewPosition", out var point) && point.TypeName == "Vector3f" &&
                point.Value == null && !point.IsArray)
                fields[point.Name] = Value.Group(point.Name, "Vector3", point.Children);
            fields.TryAdd("ViewPosition", Value.Group("ViewPosition", "Vector3", new[] {
                Value.Scalar("x", "float", view.X), Value.Scalar("y", "float", view.Y), Value.Scalar("z", "float", view.Z)
            }));
            if (fields.TryGetValue("customExpressions", out var expressions) && expressions.GetValue<bool>() &&
                (!fields.ContainsKey("expressionsMenu") || !fields.ContainsKey("expressionParameters")))
                throw new InvalidDataException("Missing custom expression fields.");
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
            if (!fields.ContainsKey("animationHashSet") &&
                AnimationHashes(root, fields["baseAnimationLayers"]) is { } hashes)
                Add(fields, hashes);
            var schema = ComponentLayout.DescriptorFields().ToArray();
            foreach (var field in schema)
                if (!fields.ContainsKey(field.Name))
                    Add(fields, DescriptorDefault(field, field.Name));
            return new AvatarScriptData("AvatarDescriptor", fields, schema);
        }

        internal void Write(BinaryWriter writer, PrefabPlan plan)
        {
            PlayerReference Resolve(Value field) => field.TypeName switch
            {
                "PPtr<$VRCExpressionsMenu>" => plan.Playback.Link(field, "$VRCExpressionsMenu"),
                "PPtr<$VRCExpressionParameters>" => plan.Playback.Link(field, "$VRCExpressionParameters"),
                "PPtr<$AvatarMask>" => plan.Playback.Link(field, "$AvatarMask"),
                _ => plan.Components.Resolve(plan, field)
            };
            foreach (var field in Fields) field.Encode(writer, Values[field.Name], Resolve, owner);
        }
    }
}
