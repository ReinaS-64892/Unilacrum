// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Google.Protobuf;
using YamlDotNet.Core;
using Unilacrum.Yaml.Wire;
using Style = Unilacrum.Yaml.Wire.Node.Types.Style;

namespace Unilacrum.Yaml
{
    public static class YamlProtobuf
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public static void Encode(Stream yaml, Stream protobuf, bool includeSource = true) =>
            ToMessage(UnityYamlFile.Read(yaml), includeSource).WriteTo(protobuf);

        public static void Decode(Stream protobuf, Stream yaml)
        {
            var message = YamlFile.Parser.ParseFrom(protobuf);
            var bytes = Utf8.GetBytes(FromMessage(message).Source);
            yaml.Write(bytes, 0, bytes.Length);
        }

        private static ByteString Digest(ByteString bytes)
        {
            using var sha = SHA256.Create();
            return ByteString.CopyFrom(sha.ComputeHash(bytes.ToByteArray()));
        }

        public static YamlFile ToMessage(UnityYamlFile file, bool includeSource = true)
        {
            var message = new YamlFile { Major = 1 };
            if (includeSource)
            {
                message.Source = ByteString.CopyFrom(file.Source, Utf8);
                message.SourceSha256 = Digest(message.Source);
            }

            // Traverse spans in source order instead of re-encoding each prefix.
            int cursor = 0;
            uint bytes = 0;
            uint Position(int index)
            {
                if (!includeSource) return 0;
                bytes += (uint)Utf8.GetByteCount(file.Source.AsSpan(cursor, index - cursor));
                cursor = index;
                return bytes;
            }

            foreach (var input in file.Documents)
                message.Documents.Add(ToDocument(input, Position));
            return message;
        }

        public static Document ToDocument(UnityDocument input) => ToDocument(input, _ => 0);

        private static Document ToDocument(UnityDocument input, Func<int, uint> Position)
        {
            void Visit(Document doc, YamlNode node)
            {
                var wire = new Node { Tag = node.Tag ?? "", ByteOffset = Position(node.Offset) };
                doc.Nodes.Add(wire);
                switch (node)
                {
                    case YamlScalar scalar:
                        wire.Scalar = scalar.Value;
                        wire.Style = scalar.Style switch
                        {
                            ScalarStyle.SingleQuoted => Style.SingleQuoted,
                            ScalarStyle.DoubleQuoted => Style.DoubleQuoted,
                            ScalarStyle.Literal => Style.Literal,
                            ScalarStyle.Folded => Style.Folded,
                            _ => Style.Plain
                        };
                        break;
                    case YamlSequence sequence:
                        wire.Sequence = (uint)sequence.Items.Count;
                        wire.Flow = sequence.Flow;
                        foreach (var item in sequence.Items) Visit(doc, item);
                        break;
                    case YamlMapping mapping:
                        wire.Mapping = (uint)mapping.Entries.Count;
                        wire.Flow = mapping.Flow;
                        foreach (var (key, value) in mapping.Entries)
                        {
                            Visit(doc, key);
                            Visit(doc, value);
                        }
                        break;
                    default: throw new InvalidDataException("Unknown syntax node.");
                }
                wire.ByteLength = Position(node.Offset + node.Length) - wire.ByteOffset;
            }

            var result = new Document { Stripped = input.Stripped };
            if (input.ClassId.HasValue) result.ClassId = input.ClassId.Value;
            if (input.FileId.HasValue) result.FileId = input.FileId.Value;
            Visit(result, input.Root);
            return result;
        }

        public static UnityYamlFile FromMessage(YamlFile message)
        {
            if (message.Major != 1)
                throw new NotSupportedException($"Unsupported YAML format {message.Major}.");
            if (message.HasSource)
            {
                if (!Digest(message.Source).Equals(message.SourceSha256))
                    throw new InvalidDataException("YAML source checksum mismatch.");
                var original = UnityYamlFile.Parse(message.Source.ToString(Utf8));
                var baseline = ToMessage(original);
                if (Equivalent(message, baseline, comparePresentation: true)) return original;
                // Only use offsets from the freshly parsed source. Never apply untrusted spans.
                var edited = YamlWriter.Patch(message, baseline);
                if (edited != null) return Verify(message, edited);
            }
            return Verify(message, YamlWriter.Render(message));
        }

        private static UnityYamlFile Verify(YamlFile expected, string text)
        {
            var parsed = UnityYamlFile.Parse(text);
            if (!Equivalent(expected, ToMessage(parsed, false), comparePresentation: false))
                throw new InvalidDataException("Emitted YAML changed the document structure or scalar values.");
            return parsed;
        }

        private static bool Equivalent(YamlFile a, YamlFile b, bool comparePresentation)
        {
            if (a.Documents.Count != b.Documents.Count) return false;
            for (int i = 0; i < a.Documents.Count; i++)
                if (!SameStructure(a.Documents[i], b.Documents[i], comparePresentation)) return false;
            return true;
        }

        public static bool SameStructure(Document x, Document y, bool comparePresentation = false)
        {
            if (!SameHeader(x, y) || x.Nodes.Count != y.Nodes.Count) return false;
            for (int j = 0; j < x.Nodes.Count; j++)
            {
                var first = x.Nodes[j];
                var second = y.Nodes[j];
                if (!SameNode(first, second, comparePresentation) || first.Scalar != second.Scalar)
                    return false;
            }
            return true;
        }

        internal static bool SameHeader(Document a, Document b) =>
            a.HasClassId == b.HasClassId && a.ClassId == b.ClassId &&
            a.HasFileId == b.HasFileId && a.FileId == b.FileId && a.Stripped == b.Stripped;

        internal static bool SameNode(Node a, Node b, bool presentation) =>
            a.KindCase == b.KindCase && a.Mapping == b.Mapping && a.Sequence == b.Sequence &&
            a.Tag == b.Tag && (!presentation || (a.Flow == b.Flow && a.Style == b.Style));
    }
}
