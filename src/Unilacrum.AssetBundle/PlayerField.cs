// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.IO;
using System.Linq;

namespace Unilacrum.AssetBundle
{
    internal sealed partial class TypeTree
    {
        // Use a declared player schema, including for empty arrays. The snapshot
        // supplies values and references, never new player types or script names.
        internal sealed class PlayerField
        {
            public readonly string Type, Name, Source;
            public readonly int Size, Flags;
            readonly int childFlags;
            readonly int? arrayLayout;
            readonly string? editorLabel;
            public readonly ushort Version;
            public readonly PlayerField[] Members;
            public readonly PlayerField? Element;

            public PlayerField(string type, string name, int size, int flags = 0, ushort version = 1,
                PlayerField[]? members = null, PlayerField? element = null, string? source = null, int childFlags = 0, string? editorLabel = null,
                int? arrayFlags = null)
            {
                Type = type;
                Name = name;
                Source = source ?? type switch
                {
                    "unsigned int" => "uint",
                    "Vector2f" => "Vector2",
                    "Vector3f" => "Vector3",
                    "Vector4f" => "Vector4",
                    "Quaternionf" => "Quaternion",
                    "ColorRGBA" => "Color",
                    "UInt16" => "ushort",
                    "SInt16" => "short",
                    "UInt8" => "byte",
                    "SInt8" => "sbyte",
                    _ => type
                };
                Size = size;
                Flags = flags;
                Version = version;
                this.childFlags = childFlags;
                arrayLayout = arrayFlags;
                this.editorLabel = editorLabel;
                Members = members ?? Array.Empty<PlayerField>();
                Element = element;
            }

            // A field's own padding never propagates to its children. Only
            // explicitly declared metadata applies to the entire subtree.
            internal PlayerField WithFlags(int flags, int descendants = 0) =>
                new(Type, Name, Size, Flags | flags, Version, Members, Element, Source, childFlags | descendants, editorLabel, arrayLayout);

            internal PlayerField WithEditorLabel(string label) =>
                new(Type, Name, Size, Flags, Version, Members, Element, Source, childFlags, label, arrayLayout);

            public void Describe(TypeTree tree, int inherited = 0)
            {
                int flags = Flags | inherited;
                if (Type == "string") tree.Text(Name, flags);
                else if (Type.StartsWith("PPtr<", StringComparison.Ordinal))
                    tree.Pointer(Type.Substring(5, Type.Length - 6), Name, flags);
                else tree.Field(Type, Name, Size, flags, () =>
                {
                    int nested = inherited | childFlags;
                    if (Element != null)
                    {
                        int arrayFlags = Flags & Variable;
                        if (Type == "vector" && arrayFlags != 0)
                            arrayFlags = Align | (Element.Flags & Variable);
                        tree.Items(nested, () => Element.Describe(tree, nested), arrayLayout ?? arrayFlags);
                    }
                    foreach (var member in Members) member.Describe(tree, nested);
                }, Version);
            }

            internal void Encode(BinaryWriter writer, SnapshotField value, Func<SnapshotField, PlayerReference>? resolve = null,
                string? owner = null) => Encode(writer, value, resolve, false, owner);

            string Path(string? parent) => parent == null ? Name :
                Name == "data" && parent.EndsWith("]", StringComparison.Ordinal) ? parent : parent + "." + Name;

            void Encode(BinaryWriter writer, SnapshotField value, Func<SnapshotField, PlayerReference>? resolve, bool omitKeys,
                string? parent)
            {
                bool pointer = Type.StartsWith("PPtr<", StringComparison.Ordinal);
                if (value.Name != Name || value.TypeName != Source || value.IsReference != pointer ||
                    value.IsArray != (Element != null))
                    throw new InvalidDataException($"Expected {Source} {Name}, got {value.TypeName} {value.Name}.");
                if (pointer)
                {
                    if (resolve == null) throw new InvalidDataException($"No resolver for {Name}.");
                    PrefabBundleWriter.Reference(writer, resolve(value));
                }
                else if (Element != null)
                {
                    if (value.ElementType != Element.Source)
                        throw new InvalidDataException($"Expected {Element.Source} entries in {Name}.");
                    writer.Write(omitKeys ? 0 : value.Children.Count);
                    if (!omitKeys && value.Children.Count > 0)
                    {
                        string path = Path(parent);
                        for (int i = 0; i < value.Children.Count; i++)
                            Element.Encode(writer, value.Children[i], resolve, false, $"{path}[{i}]");
                    }
                    if ((Flags & Variable) != 0 && Type == "vector") PrefabBundleWriter.Align(writer, 4);
                }
                else if (Members.Length > 0 && Type != "BitField")
                {
                    // Editor snapshots include tangentMode between the slopes
                    // and weights. The player uses the evaluated slopes directly.
                    bool editorKey = Type == "Keyframe" && value.Children.Count == Members.Length + 1 &&
                        value.Children[4] is { Name: "tangentMode", TypeName: "int", Value: long };
                    // Custom particle streams have a string label after each
                    // color or curve in the Editor. Require all labels or none.
                    bool labels = !editorKey && value.Children.Count != Members.Length;
                    if (labels && value.Children.Count != Members.Length + Members.Count(m => m.editorLabel != null))
                        throw new InvalidDataException($"Unexpected {Name} member count.");
                    if (omitKeys && Type == "Gradient")
                        value = Name == "minGradient" ? ComponentLayout.InactiveGradient.Min : ComponentLayout.InactiveGradient.Max;
                    string path = Path(parent);
                    int index = 0;
                    foreach (var member in Members)
                    {
                        if (editorKey && index == 4) index++;
                        // Preserve both editor curves in the snapshot. In the player
                        // only Curve (max) and TwoCurves (both) use their keys.
                        bool skip = omitKeys && member.Name == "m_Curve";
                        if (Type == "MinMaxCurve" && member.Type == "AnimationCurve")
                        {
                            ulong mode = value.Children[0].GetValue<ulong>();
                            if (mode > 3) throw new InvalidDataException("Invalid particle curve mode.");
                            skip = mode != 2 && (mode != 1 || member.Name != "maxCurve");
                        }
                        else if (Type == "MinMaxGradient" && member.Type == "Gradient")
                        {
                            ulong mode = value.Children[0].GetValue<ulong>();
                            if (mode > 4) throw new InvalidDataException("Invalid particle gradient mode.");
                            // Gradient and RandomColor use the maximum. Only
                            // TwoGradients uses both. Keep both color scalars.
                            skip = mode is 0 or 2 || (mode != 3 && member.Name == "minGradient");
                        }
                        member.Encode(writer, value.Children[index++], resolve, skip, path);
                        if (labels && member.editorLabel != null)
                        {
                            var label = value.Children[index++];
                            if (label.Name != member.editorLabel || label.TypeName != "string" ||
                                label.IsReference || label.Value is not string)
                                throw new InvalidDataException($"Expected string {member.editorLabel}.");
                        }
                    }
                }
                else
                {
                    try { WriteScalar(writer, value, parent); }
                    catch (OverflowException e)
                    {
                        throw new InvalidDataException($"Value of {Name} is outside the range of {Type}.", e);
                    }
                }
                if ((Flags & Align) != 0) PrefabBundleWriter.Align(writer, 4);
            }

            void WriteScalar(BinaryWriter writer, SnapshotField value, string? parent)
            {
                switch (Type)
                {
                    case "bool": writer.Write(value.GetValue<bool>()); break;
                    case "BitField":
                    case "int": writer.Write(checked((int)value.GetValue<long>())); break;
                    case "unsigned int" when Source == "Enum": writer.Write(checked((uint)value.GetValue<long>())); break;
                    case "unsigned int": writer.Write(checked((uint)value.GetValue<ulong>())); break;
                    case "UInt8" when Source == "bool": writer.Write(value.GetValue<bool>()); break;
                    case "UInt8" when Source == "Enum": writer.Write(checked((byte)value.GetValue<long>())); break;
                    case "UInt8": writer.Write(checked((byte)value.GetValue<ulong>())); break;
                    case "SInt8": writer.Write(checked((sbyte)value.GetValue<long>())); break;
                    case "UInt16": writer.Write(checked((ushort)value.GetValue<ulong>())); break;
                    case "SInt16": writer.Write(checked((short)value.GetValue<long>())); break;
                    case "float":
                        float f = value.GetValue<float>();
                        // Unity uses infinite slopes for stepped animation keys.
                        // Joints default to unbreakable and PhysBones can have unbounded stretch.
                        bool limit = Name is "m_BreakForce" or "m_BreakTorque" or "maxStretch";
                        // ComponentLayout checks the pair used to hide a mesh
                        // before the first frame of its scale animation.
                        bool hidden = (parent, Name) is ("VRCScaleConstraint", "GlobalWeight")
                            or ("VRCScaleConstraint.Sources.source0", "Weight");
                        if (float.IsNaN(f) && !hidden || float.IsInfinity(f) && Name is not ("inSlope" or "outSlope") &&
                            !(limit && f > 0))
                            throw new InvalidDataException($"Non-finite {Path(parent)}.");
                        writer.Write(f);
                        break;
                    case "string": PrefabBundleWriter.Text(writer, value.GetValue<string>()); break;
                    default: throw new InvalidDataException($"Unsupported player field {Type}.");
                }
            }
        }
    }
}
