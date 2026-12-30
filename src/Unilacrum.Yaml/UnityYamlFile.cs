// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Unilacrum.Yaml
{
    public sealed class UnityYamlFile
    {
        internal static readonly Regex Header = new Regex(
            @"^---[ \t]+!u!([0-9]+)[ \t]+&(-?[0-9]+)([ \t]+stripped)?[ \t]*(?:#.*)?$",
            RegexOptions.CultureInvariant);
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        public string Source { get; }
        public IReadOnlyList<UnityDocument> Documents { get; }

        internal UnityYamlFile(string source, List<UnityDocument> documents)
        {
            Source = source;
            Documents = documents.AsReadOnly();
        }

        public string Raw(YamlNode node) => Source.Substring(node.Offset, node.Length);

        public (int Offset, int Length) Utf8Range(YamlNode node) =>
            (Utf8.GetByteCount(Source.AsSpan(0, node.Offset)),
             Utf8.GetByteCount(Source.AsSpan(node.Offset, node.Length)));

        public static UnityYamlFile Read(Stream input)
        {
            using var reader = new StreamReader(input, Utf8, false, 4096, leaveOpen: true);
            return Parse(reader.ReadToEnd());
        }

        public static UnityYamlFile Parse(string source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            int offset = source.StartsWith("\uFEFF", StringComparison.Ordinal) ? 1 : 0;
            var text = source.Substring(offset);
            var headers = new Dictionary<long, (int ClassId, long FileId, bool Stripped)>();
            // Leave the document markers and line lengths intact. The generic parser
            // otherwise treats stripped as content and loses !u! after the first document.
            var normalized = Regex.Replace(text, @"^---[ \t]+!u![^\r\n]*", match =>
            {
                var parts = Header.Match(match.Value);
                if (!parts.Success ||
                    !int.TryParse(parts.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int cls) ||
                    !long.TryParse(parts.Groups[2].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long id) ||
                    id == 0)
                    throw new InvalidDataException($"Invalid Unity document header at offset {match.Index + offset}.");
                headers.Add(match.Index + 3, (cls, id, parts.Groups[3].Success));
                return "---" + new string(' ', match.Length - 3);
            }, RegexOptions.Multiline);

            var documents = new List<UnityDocument>();
            var ids = new HashSet<long>();
            try
            {
                var parser = new Parser(new StringReader(normalized));
                parser.Consume<StreamStart>();
                while (!parser.TryConsume<StreamEnd>(out _))
                {
                    var start = parser.Consume<DocumentStart>();
                    var root = ReadNode(parser, offset, 0);
                    parser.Consume<DocumentEnd>();
                    if (headers.TryGetValue(start.End.Index, out var header))
                    {
                        if (!ids.Add(header.FileId))
                            throw new InvalidDataException($"Duplicate fileID {header.FileId} at line {start.End.Line}.");
                        if (root is not YamlMapping)
                            throw new InvalidDataException($"Expected a Unity object at line {start.End.Line}.");
                        documents.Add(new UnityDocument(header.ClassId, header.FileId, header.Stripped, root));
                    }
                    else documents.Add(new UnityDocument(null, null, false, root));
                }
            }
            catch (YamlException ex)
            {
                throw new InvalidDataException($"YAML line {ex.Start.Line}, column {ex.Start.Column}: {ex.Message}", ex);
            }
            if (ids.Count != headers.Count || (headers.Count > 0 && documents.Count != headers.Count))
                throw new InvalidDataException("Missing or inconsistent Unity document headers.");
            return new UnityYamlFile(source, documents);
        }

        private static YamlNode ReadNode(IParser parser, int offset, int depth)
        {
            if (depth > 128) throw new InvalidDataException("YAML nesting exceeds 128 levels.");
            if (parser.Current is NodeEvent node && !node.Anchor.IsEmpty)
                throw new InvalidDataException($"Unsupported anchor at line {node.Start.Line}.");
            if (parser.TryConsume<Scalar>(out var scalar)) return new YamlScalar(scalar, offset);
            if (parser.TryConsume<SequenceStart>(out var seq))
            {
                var items = new List<YamlNode>();
                while (!parser.Accept<SequenceEnd>(out _)) items.Add(ReadNode(parser, offset, depth + 1));
                return new YamlSequence(seq, parser.Consume<SequenceEnd>(), offset, items);
            }
            if (parser.TryConsume<MappingStart>(out var map))
            {
                var entries = new List<(YamlNode, YamlNode)>();
                while (!parser.Accept<MappingEnd>(out _))
                    entries.Add((ReadNode(parser, offset, depth + 1), ReadNode(parser, offset, depth + 1)));
                return new YamlMapping(map, parser.Consume<MappingEnd>(), offset, entries);
            }
            throw new InvalidDataException($"Unsupported YAML event at line {parser.Current?.Start.Line}.");
        }
    }
}
