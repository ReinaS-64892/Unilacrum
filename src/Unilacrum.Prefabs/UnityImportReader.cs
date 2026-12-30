// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text;
using Unilacrum.Yaml;
using VYaml.Parser;
using YamlDotNet.Core;
using Event = VYaml.Parser.ParseEventType;

namespace Unilacrum.Prefabs;

// Import only. The public syntax API and source-preserving conversions still
// use YamlDotNet, which supplies precise source ranges for every node.
internal ref struct UnityImportReader
{
    static readonly UTF8Encoding Utf8 = new(false, true);
    readonly ReadOnlySpan<byte> source;
    YamlParser parser;
    int cursor;
    int lineNumber = 1;

    UnityImportReader(Memory<byte> bytes)
    {
        source = bytes.Span;
        parser = YamlParser.FromBytes(bytes);
        parser.MaxDepth = 129;
    }

    internal static UnityYamlFile Read(Stream input)
    {
        if (!input.CanSeek || input.Length - input.Position is < 12 or > int.MaxValue)
            return UnityYamlFile.Read(input);
        var bytes = new byte[(int)(input.Length - input.Position)];
        input.ReadExactly(bytes);
        if (TryRead(bytes) is { } file) return file;
        using var buffer = new MemoryStream(bytes, writable: false);
        return UnityYamlFile.Read(buffer);
    }

    internal static UnityYamlFile? TryRead(Memory<byte> bytes)
    {
        if (bytes.Span.StartsWith("\uFEFF"u8)) bytes = bytes[3..];
        ReadOnlySpan<byte> text = bytes.Span;
        if (!text.StartsWith("--- !u!"u8) && !text.StartsWith("%YAML 1.1"u8)) return null;
        Utf8.GetCharCount(text); // Reject invalid UTF-8 before decoding individual scalars.
        try { return new UnityImportReader(bytes).Documents(); }
        catch (Exception e) when (e is VYaml.YamlException or InvalidDataException or OverflowException)
        {
            // Let the full parser handle uncommon syntax and produce diagnostics.
            return null;
        }
    }

    UnityYamlFile? Documents()
    {
        var docs = new List<UnityDocument>();
        var ids = new HashSet<long>();
        if (source.StartsWith("%YAML"u8) &&
            (!Line().SequenceEqual("%YAML 1.1"u8) || !Line().SequenceEqual("%TAG !u! tag:unity3d.com,2011:"u8)))
            return null;
        parser.Read();
        parser.ReadWithVerify(Event.StreamStart);
        while (!parser.End)
        {
            Space();
            var header = UnityYamlFile.Header.Match(Utf8.GetString(Line()));
            if (!header.Success ||
                !int.TryParse(header.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int cls) ||
                !long.TryParse(header.Groups[2].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long id) ||
                id == 0 || !ids.Add(id)) return null;
            parser.ReadWithVerify(Event.DocumentStart);
            if (parser.CurrentEventType != Event.MappingStart ||
                !parser.TryGetCurrentAnchor(out var anchor) || anchor.Name != header.Groups[2].Value ||
                !parser.TryGetCurrentTag(out var tag) || tag.ToString() != "!u!" + header.Groups[1].Value ||
                parser.UnityStrippedMark != header.Groups[3].Success) return null;
            docs.Add(new UnityDocument(cls, id, parser.UnityStrippedMark, Node(0)));
            parser.ReadWithVerify(Event.DocumentEnd);
        }
        Space();
        return cursor == source.Length && ids.Count > 0 ? new UnityYamlFile("", docs) : null;
    }

    ReadOnlySpan<byte> Line()
    {
        int count = source[cursor..].IndexOf((byte)'\n');
        if (count < 0) throw new InvalidDataException();
        var line = source.Slice(cursor, count);
        cursor += count + 1;
        lineNumber++;
        return line.TrimEnd((byte)'\r');
    }

    void Space()
    {
        while (cursor < source.Length && source[cursor] is 32 or 10 or 13)
            if (source[cursor++] == '\n') lineNumber++;
    }

    bool Take(char c)
    {
        Space();
        if (cursor >= source.Length || source[cursor] != c) return false;
        cursor++;
        return true;
    }

    void Require(char c)
    {
        if (!Take(c)) throw new InvalidDataException();
    }

    // VYaml exposes scalar positions but not collection delimiters. Follow
    // punctuation between scalars to retain flow style, including empty []/{}.
    YamlNode Node(int depth)
    {
        if (depth > 128 || depth != 0 && (parser.TryGetCurrentTag(out _) || parser.TryGetCurrentAnchor(out _)))
            throw new InvalidDataException();
        Space();
        int line = lineNumber;
        if (parser.CurrentEventType == Event.Scalar)
        {
            string? value = parser.GetScalarAsString();
            var style = ScalarStyle.Plain;
            if (value != null)
            {
                if (cursor != parser.CurrentEventStart.Position || cursor >= source.Length) throw new InvalidDataException();
                line = parser.CurrentEventStart.Line + 1;
                lineNumber = parser.CurrentEventEnd.Line + 1;
                style = (char)source[cursor] switch
                {
                    '\'' => ScalarStyle.SingleQuoted,
                    '"' => ScalarStyle.DoubleQuoted,
                    '|' or '>' => throw new InvalidDataException(),
                    _ => ScalarStyle.Plain
                };
                cursor = checked((int)parser.CurrentEventEnd.Position);
            }
            parser.Read();
            return new YamlScalar(line, value ?? "", style);
        }
        if (parser.CurrentEventType == Event.SequenceStart)
        {
            bool flow = Take('[');
            parser.Read();
            var items = new List<YamlNode>();
            while (parser.CurrentEventType != Event.SequenceEnd)
            {
                if (!flow) Require('-');
                else if (items.Count != 0) Require(',');
                items.Add(Node(depth + 1));
            }
            if (flow) Require(']');
            parser.Read();
            return new YamlSequence(line, flow, items);
        }
        if (parser.CurrentEventType != Event.MappingStart) throw new InvalidDataException();
        bool inline = Take('{');
        parser.Read();
        var entries = new List<(YamlNode, YamlNode)>();
        while (parser.CurrentEventType != Event.MappingEnd)
        {
            if (inline && entries.Count != 0) Require(',');
            var key = Node(depth + 1);
            Require(':');
            entries.Add((key, Node(depth + 1)));
        }
        if (inline) Require('}');
        parser.Read();
        return new YamlMapping(line, inline, entries);
    }
}
