// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using F = Unilacrum.SnapshotField;
using Field = Unilacrum.AssetBundle.TypeTree.PlayerField;
using Kind = Unilacrum.Yaml.Wire.Node.KindOneofCase;

namespace Unilacrum.AssetBundle
{
    // Project serialized script values with the same field descriptions used by
    // the writer. In particular, an empty YAML list does not declare its type.
    internal static class AvatarScriptBuilder
    {
        internal static ObjectSnapshot Build(string key, string type, ComponentValue fields,
            Func<string, ComponentValue, string> resolve)
        {
            var values = new List<F> {
                F.Scalar("m_Enabled", "bool", Boolean(fields.Values("m_Enabled").SingleOrDefault()?.Scalar ?? "1"))
            };
            bool descriptor = type == "VRCAvatarDescriptor";
            if (descriptor)
            {
                foreach (var field in ComponentLayout.DescriptorFields())
                {
                    // The writer supplies the SDK profile defaults and layer order
                    // when the prefab has no custom layers. Never import a blueprint.
                    if (field.Name is "unityVersion" or "sdkVersion" or "AnimationPreset" or "animationHashSet") continue;
                    if (field.Name is "baseAnimationLayers" or "specialAnimationLayers" &&
                        !Boolean(fields.Values("customizeAnimationLayers").SingleOrDefault()?.Scalar ?? "0")) continue;
                    if (fields.Values(field.Name).SingleOrDefault() is { } value)
                        values.Add(Read(field, value, resolve, type));
                }
                return new ObjectSnapshot(key, type, values, "VRC.SDK3.Avatars.Components", "VRCSDK3A.dll");
            }
            var layout = ComponentLayout.ImportScript(type);
            if (key.StartsWith("AvatarBehaviour.", StringComparison.Ordinal) ||
                key.StartsWith("AvatarExpressions.", StringComparison.Ordinal))
                values.Add(F.Scalar("m_Name", "string", fields.Values("m_Name").SingleOrDefault()?.Scalar ?? ""));
            foreach (var field in layout.Fields)
                values.Add(Read(field, fields.Values(field.Name).SingleOrDefault(), resolve, type));
            return new ObjectSnapshot(key, type, values, layout.Identity.Namespace, layout.Identity.Assembly);
        }

        static bool Boolean(string text) => text switch {
            "0" or "false" => false, "1" or "true" => true,
            _ => throw new InvalidDataException("Expected a serialized boolean.")
        };

        static F Read(Field field, ComponentValue? value, Func<string, ComponentValue, string> resolve, string owner)
        {
            string name = field.Name, type = field.Source;
            if (field.Element is { } element)
            {
                IEnumerable<F> Items()
                {
                    if (value == null) yield break;
                    if (value.Kind == Kind.Scalar)
                    {
                        // Unity stores some primitive arrays as little-endian hex.
                        string hex = value.Scalar;
                        if (hex.Length == 0) yield break;
                        if (element.Source != "int" || hex.Length % 8 != 0)
                            throw new InvalidDataException($"Invalid packed array at {name}.");
                        for (int i = 0; i < hex.Length; i += 8)
                        {
                            int n = BinaryPrimitives.ReverseEndianness(int.Parse(hex.Substring(i, 8),
                                NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                            yield return F.Scalar("data", "int", n);
                        }
                        yield break;
                    }
                    foreach (var item in value.Items) yield return Read(element, item, resolve, owner);
                }
                return F.Group(name, type, Items(), element.Source);
            }
            if (type.StartsWith("PPtr<", StringComparison.Ordinal))
                return F.Reference(name, type, value == null || value["fileID"].Scalar == "0" ? "" : resolve(type, value));
            if (field.Members.Length > 0)
            {
                if (owner == "VRCAnimatorPlayAudio" && name is "Volume" or "Pitch" && value == null)
                    value = ComponentValue.Mapping(("x", ComponentValue.Text("1")), ("y", ComponentValue.Text("1")));
                var members = field.Members.Select(child => Read(child, value?.Values(child.Name).SingleOrDefault(),
                    resolve, field.Type));
                return F.Group(name, type, members);
            }
            // Defaults for fields added to the SDK after older prefabs were authored.
            string text = value?.Scalar ?? Default(owner, name, type);
            return type switch
            {
                "string" => F.Scalar(name, type, text),
                "bool" => F.Scalar(name, type, Boolean(text)),
                "Enum" or "int" => F.Scalar(name, type, int.Parse(text, CultureInfo.InvariantCulture)),
                "byte" => F.Scalar(name, type, (uint)byte.Parse(text, CultureInfo.InvariantCulture)),
                "float" => F.Scalar(name, type, text switch
                {
                    ".inf" or "+.inf" => float.PositiveInfinity,
                    "-.inf" => float.NegativeInfinity,
                    _ => float.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture)
                }),
                _ => throw new NotSupportedException($"Unsupported {type} at {name}.")
            };
        }

        static string Default(string owner, string name, string type) => (owner, name) switch {
            ("VRCAnimatorPlayAudio", "VolumeApplySettings" or "PitchApplySettings" or "ClipsApplySettings"
                or "LoopApplySettings" or "PlayOnEnter" or "StopOnEnter") => "1",
            // An older serialized PhysBone with no ignoreOtherPhysBones
            // field loads as false. A newly added component sets it to true.
            ("VRCPhysBone", "showGizmos" or "allowCollision" or "allowGrabbing" or "allowPosing") => "1",
            ("VRCPhysBone", "pull" or "spring" or "stiffness") => "0.2",
            ("VRCPhysBone", "maxAngleX" or "maxAngleZ") => "45",
            ("VRCPhysBone", "grabMovement" or "boneOpacity" or "limitOpacity") => "0.5",
            ("VRCPhysBone", var f) when f.StartsWith("foldout_", StringComparison.Ordinal) && f != "foldout_gizmos" => "1",
            ("VRCPhysBoneCollider", "globalCollisionAllowSelf" or "globalCollisionAllowOthers" or "_globalCollisionSerializationVersion") => "1",
            ("VRCPhysBoneCollider", "radius") => "0.5",
            ("VRCPhysBoneCollider", "height") => "2",
            ("PermissionFilter", "allowSelf" or "allowOthers") => "1",
            ("PermissionFilter", "contentTypes") => "-1",
            ("AnimationCurve", "m_PreInfinity" or "m_PostInfinity") => "2",
            ("AnimationCurve", "m_RotationOrder") => "4",
            ("Parameter", "saved" or "networkSynced" or "valueMax" or "chance") => "1",
            ("Parameter", "bitWidth") => "8",
            ("Quaternionf", "w") or ("EyeRotations", "linked") or ("ColliderConfig", "isMirrored") => "1",
            ("EyeMovements", "confidence" or "excitement") => "0.5",
            _ => type == "string" ? "" : "0"
        };
    }

    internal sealed partial class ComponentLayout
    {
        internal static ComponentLayout ImportScript(string name) =>
            name is "VRCPhysBone" or "VRCPhysBoneCollider" or "VRCStation" ? Layouts[name] :
            PlaybackScripts.SingleOrDefault(s => s.Identity.Name == name) ??
                throw new NotSupportedException("Unsupported avatar script type.");
    }
}
