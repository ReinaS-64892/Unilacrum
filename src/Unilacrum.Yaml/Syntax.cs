// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Unilacrum.Yaml
{
    public sealed class UnityDocument
    {
        public int? ClassId { get; }
        public long? FileId { get; }
        public bool Stripped { get; }
        public YamlNode Root { get; }

        internal UnityDocument(int? classId, long? fileId, bool stripped, YamlNode root)
        {
            ClassId = classId;
            FileId = fileId;
            Stripped = stripped;
            Root = root;
        }
    }

    public abstract class YamlNode
    {
        public int Line { get; }
        public int Column { get; }
        public int Offset { get; }
        public int Length { get; }
        public string? Tag { get; }

        // Import projections are never used for source edits or byte ranges.
        internal YamlNode(int line) { Line = line; Column = 1; }

        internal YamlNode(NodeEvent start, ParsingEvent end, int sourceOffset)
        {
            Line = checked((int)start.Start.Line);
            Column = checked((int)start.Start.Column);
            Offset = checked((int)start.Start.Index + sourceOffset);
            Length = checked((int)(end.End.Index - start.Start.Index));
            Tag = start.Tag.IsEmpty ? null : start.Tag.Value;
        }
    }

    public sealed class YamlScalar : YamlNode
    {
        public string Value { get; }
        public ScalarStyle Style { get; }

        internal YamlScalar(int line, string value, ScalarStyle style) : base(line)
        {
            Value = value;
            Style = style;
        }

        internal YamlScalar(Scalar scalar, int offset) : base(scalar, scalar, offset)
        {
            Value = scalar.Value;
            Style = scalar.Style;
        }
    }

    public sealed class YamlSequence : YamlNode
    {
        public bool Flow { get; }
        public IReadOnlyList<YamlNode> Items { get; }
        internal YamlSequence(int line, bool flow, List<YamlNode> items) : base(line)
        {
            Flow = flow;
            Items = items;
        }

        internal YamlSequence(SequenceStart start, SequenceEnd end, int offset, List<YamlNode> items)
            : base(start, end, offset)
        {
            Flow = start.Style == SequenceStyle.Flow;
            Items = items.AsReadOnly();
        }
    }

    public sealed class YamlMapping : YamlNode
    {
        public bool Flow { get; }
        // A list preserves order and duplicate keys in legacy serialized fields.
        public IReadOnlyList<(YamlNode Key, YamlNode Value)> Entries { get; }
        internal YamlMapping(int line, bool flow, List<(YamlNode, YamlNode)> items) : base(line)
        {
            Flow = flow;
            Entries = items;
        }

        internal YamlMapping(MappingStart start, MappingEnd end, int offset, List<(YamlNode, YamlNode)> entries)
            : base(start, end, offset)
        {
            Flow = start.Style == MappingStyle.Flow;
            Entries = entries.AsReadOnly();
        }

        public IEnumerable<YamlNode> Values(string key)
        {
            foreach (var entry in Entries)
                if (entry.Key is YamlScalar scalar && scalar.Value == key)
                    yield return entry.Value;
        }
    }
}
