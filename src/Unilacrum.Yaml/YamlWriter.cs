// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Globalization;
using System.IO;
using System.Text;
using Unilacrum.Yaml.Wire;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using Style = Unilacrum.Yaml.Wire.Node.Types.Style;

namespace Unilacrum.Yaml
{
    internal static class YamlWriter
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        // Preserve comments, BOM, line endings and whitespace for simple scalar changes.
        internal static string? Patch(YamlFile edited, YamlFile original)
        {
            if (edited.Documents.Count != original.Documents.Count) return null;
            using var output = new MemoryStream();
            int cursor = 0;
            for (int i = 0; i < edited.Documents.Count; i++)
            {
                var doc = edited.Documents[i];
                var previous = original.Documents[i];
                if (!YamlProtobuf.SameHeader(doc, previous) || doc.Nodes.Count != previous.Nodes.Count) return null;
                for (int j = 0; j < doc.Nodes.Count; j++)
                {
                    var node = doc.Nodes[j];
                    var old = previous.Nodes[j];
                    if (!YamlProtobuf.SameNode(node, old, true)) return null;
                    if (node.Scalar == old.Scalar) continue;
                    if (node.Tag.Length != 0 || old.ByteLength == 0 ||
                        node.Style is Style.Literal or Style.Folded) return null;
                    int start = (int)old.ByteOffset;
                    output.Write(original.Source.Span.Slice(cursor, start - cursor));
                    var value = node.Scalar;
                    if (node.Style == Style.SingleQuoted && !value.Contains('\n') && !value.Contains('\r'))
                        value = "'" + value.Replace("'", "''") + "'";
                    else if (node.Style != Style.Plain || !SafePlain(value))
                        value = Quote(value);
                    output.Write(Utf8.GetBytes(value));
                    cursor = start + (int)old.ByteLength;
                }
            }
            output.Write(original.Source.Span.Slice(cursor));
            return Utf8.GetString(output.ToArray());
        }

        private static bool SafePlain(string text)
        {
            if (text.Length == 0 || text.Trim() != text || "?:!&*%|>@`".Contains(text[0])) return false;
            if (text[0] == '-' && (text.Length == 1 || char.IsWhiteSpace(text[1]))) return false;
            foreach (char c in text)
                if (char.IsControl(c) || ",[]{}:#\"'".Contains(c)) return false;
            return true;
        }

        internal static string Quote(string text)
        {
            var result = new StringBuilder("\"");
            foreach (char c in text)
            {
                if (c == '"' || c == '\\') result.Append('\\').Append(c);
                else if (char.IsControl(c) || c is '\u2028' or '\u2029')
                    result.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                else result.Append(c);
            }
            return result.Append('"').ToString();
        }

        internal static string Render(YamlFile file)
        {
            var output = new StringBuilder();
            bool unity = file.Documents.Count > 0 && file.Documents[0].HasClassId;
            if (unity) output.Append("%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n");
            foreach (var doc in file.Documents)
            {
                if (doc.HasClassId != unity || doc.HasFileId != unity ||
                    (unity && (doc.FileId == 0 || doc.ClassId < 0)) || (!unity && doc.Stripped))
                    throw new InvalidDataException("Invalid or inconsistent Unity header.");
                if (unity)
                {
                    output.Append(FormattableString.Invariant($"--- !u!{doc.ClassId} &{doc.FileId}"));
                    output.Append(doc.Stripped ? " stripped\n" : "\n");
                }
                else if (file.Documents.Count > 1) output.Append("---\n");

                using var writer = new StringWriter(output, CultureInfo.InvariantCulture) { NewLine = "\n" };
                var emitter = new Emitter(writer, EmitterSettings.Default.WithBestWidth(int.MaxValue));
                emitter.Emit(new StreamStart());
                emitter.Emit(new DocumentStart());
                int index = 0;
                Emit(doc, ref index, emitter, 0);
                if (index != doc.Nodes.Count) throw new InvalidDataException("Trailing YAML nodes.");
                emitter.Emit(new DocumentEnd(true));
                emitter.Emit(new StreamEnd());
            }
            return output.ToString();
        }

        private static void Emit(Document doc, ref int index, IEmitter emitter, int depth)
        {
            if (depth > 128 || index >= doc.Nodes.Count)
                throw new InvalidDataException("Invalid YAML depth or missing child node.");
            var node = doc.Nodes[index++];
            var tag = node.Tag.Length == 0 ? TagName.Empty : new TagName(node.Tag);
            switch (node.KindCase)
            {
                case Node.KindOneofCase.Mapping:
                    emitter.Emit(new MappingStart(AnchorName.Empty, tag, tag.IsEmpty,
                        node.Flow ? MappingStyle.Flow : MappingStyle.Block));
                    for (uint i = 0; i < node.Mapping; i++)
                    {
                        Emit(doc, ref index, emitter, depth + 1);
                        Emit(doc, ref index, emitter, depth + 1);
                    }
                    emitter.Emit(new MappingEnd());
                    break;
                case Node.KindOneofCase.Sequence:
                    emitter.Emit(new SequenceStart(AnchorName.Empty, tag, tag.IsEmpty,
                        node.Flow ? SequenceStyle.Flow : SequenceStyle.Block));
                    for (uint i = 0; i < node.Sequence; i++) Emit(doc, ref index, emitter, depth + 1);
                    emitter.Emit(new SequenceEnd());
                    break;
                case Node.KindOneofCase.Scalar:
                    var style = node.Style switch
                    {
                        Style.Plain => ScalarStyle.Plain,
                        Style.SingleQuoted => ScalarStyle.SingleQuoted,
                        Style.DoubleQuoted => ScalarStyle.DoubleQuoted,
                        Style.Literal => ScalarStyle.Literal,
                        Style.Folded => ScalarStyle.Folded,
                        _ => throw new InvalidDataException("Unknown scalar style.")
                    };
                    // An empty plain value (key:) must not become a quoted string.
                    var scalarTag = tag.IsEmpty && style == ScalarStyle.Plain && node.Scalar.Length == 0
                        ? new TagName("tag:yaml.org,2002:null") : tag;
                    emitter.Emit(new Scalar(AnchorName.Empty, scalarTag, node.Scalar, style, tag.IsEmpty, tag.IsEmpty));
                    break;
                default: throw new InvalidDataException("Missing or unsupported YAML node kind.");
            }
        }
    }
}
