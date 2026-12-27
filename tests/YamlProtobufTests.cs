// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Google.Protobuf;
using Unilacrum.Yaml;
using Unilacrum.Yaml.Wire;
using Xunit;

public class YamlProtobufTests
{
    private const string Sample = """
        %YAML 1.1
        %TAG !u! tag:unity3d.com,2011:
        --- !u!1 &9223372036854775807
        GameObject:
          m_Name: "照明💡" # keep
          m_Component:
          - component: {fileID: -123}
          x: 0x3f800000
          x: '001'
        --- !u!114 &-123 stripped
        MonoBehaviour:
          m_GameObject: {fileID: 9223372036854775807}
          m_Data: []
          m_Name:
        """;

    [Theory]
    [InlineData(Sample)]
    [InlineData("guid: abcdef0123456789abcdef0123456789\nuserData: \n")]
    [InlineData("a: |\n  abc\n  def\n")]
    [InlineData("foo: # no value\nbar: []")]
    [InlineData("# comment only")]
    [InlineData("")]
    public void RoundTripPreservesBytesAndLeavesStreamsOpen(string text)
    {
        var bytes = Encoding.UTF8.GetBytes("\uFEFF" + text.ReplaceLineEndings("\r\n"));
        using var input = new MemoryStream(bytes);
        using var protobuf = new MemoryStream();
        using var output = new MemoryStream();
        YamlProtobuf.Encode(input, protobuf);
        protobuf.Position = 0;
        YamlProtobuf.Decode(protobuf, output);
        Assert.True(input.CanRead && output.CanWrite && protobuf.CanRead);
        Assert.Equal(bytes, output.ToArray());
    }

    [Theory]
    [InlineData(Sample)]
    [InlineData("guid: abcdef0123456789abcdef0123456789\nuserData: \n")]
    [InlineData("a: |\n  abc\n  def\n")]
    [InlineData("a: !!str 123\n")]
    [InlineData("a: [1, '002']\n---\nb: {}")]
    public void GeneratesFromStructuredDataAlone(string source)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));
        using var protobuf = new MemoryStream();
        YamlProtobuf.Encode(input, protobuf, includeSource: false);
        var wire = YamlFile.Parser.ParseFrom(protobuf.ToArray());
        Assert.False(wire.HasSource);
        var output = YamlProtobuf.FromMessage(wire);
        var rebuilt = YamlProtobuf.ToMessage(output, false);
        Assert.Equal(wire, rebuilt);
    }

    [Fact]
    public void EditsOnlyChangedScalarEvenWithForgedOffsets()
    {
        var original = "\uFEFF" + Sample.ReplaceLineEndings("\r\n");
        var message = YamlProtobuf.ToMessage(UnityYamlFile.Parse(original));
        var name = message.Documents[0].Nodes.Single(n => n.Scalar == "照明💡");
        Assert.Equal("\"照明💡\"", Encoding.UTF8.GetString(message.Source.Span.Slice((int)name.ByteOffset, (int)name.ByteLength)));
        name.ByteOffset = uint.MaxValue;
        name.Scalar = "New: \"name\"";
        var edited = YamlProtobuf.FromMessage(message);
        Assert.Equal(original.Replace("照明💡", "New: \\\"name\\\""), edited.Source);
        var index = new ReferenceIndex([new UnityAsset("a.prefab", edited)]);
        Assert.Equal(2, index.References.Count);
        Assert.All(index.References, r => Assert.Equal(ReferenceStatus.Resolved, r.Status));
    }

    [Fact]
    public void RetargetsNegativeFileIdWithoutQuotingOrReplacingUnrelatedText()
    {
        const string yaml = "--- !u!4 &-2\nTransform:\n  parent: {fileID: -8} # -8\n  name: '-8'\n";
        var message = YamlProtobuf.ToMessage(UnityYamlFile.Parse(yaml));
        message.Minor = 7;
        message.Documents[0].Nodes.First(n => n.Scalar == "-8").Scalar = "-2";
        var result = YamlProtobuf.FromMessage(message);
        Assert.Equal(yaml.Replace("fileID: -8", "fileID: -2"), result.Source);
        var index = new ReferenceIndex([new UnityAsset("a.prefab", result)]);
        Assert.Equal(ReferenceStatus.Resolved, Assert.Single(index.References).Status);
    }

    [Fact]
    public void StructuralEditsDoNotReplayStaleSource()
    {
        var message = YamlProtobuf.ToMessage(UnityYamlFile.Parse("--- !u!4 &3\nTransform: {}"));
        var doc = message.Documents[0];
        doc.FileId = -5;
        doc.Nodes.Last().Mapping = 1;
        doc.Nodes.Add(new Node { Scalar = "m_RootOrder" });
        doc.Nodes.Add(new Node { Scalar = "1" });
        var result = YamlProtobuf.FromMessage(message);
        Assert.Equal(-5, result.Documents.Single().FileId);
        Assert.Contains("m_RootOrder: 1", result.Source);
    }

    [Fact]
    public void ConstructsAUnityDocumentWithoutParsingYaml()
    {
        var message = new YamlFile { Major = 1 };
        var doc = new Document { FileId = -7, ClassId = 21 };
        message.Documents.Add(doc);
        doc.Nodes.Add(new Node { Mapping = 1 });
        doc.Nodes.Add(new Node { Scalar = "Material" });
        doc.Nodes.Add(new Node { Mapping = 1 });
        doc.Nodes.Add(new Node { Scalar = "m_Name" });
        doc.Nodes.Add(new Node { Scalar = "Red" });
        var parsed = YamlProtobuf.FromMessage(message);
        Assert.Contains("--- !u!21 &-7", parsed.Source);
        Assert.Contains("m_Name: Red", parsed.Source);
    }

    [Fact]
    public void RejectsCorruptSourceAndMalformedMessagesBeforeWriting()
    {
        var message = YamlProtobuf.ToMessage(UnityYamlFile.Parse(Sample));
        message.Source = ByteString.Empty;
        Assert.Throws<InvalidDataException>(() => YamlProtobuf.FromMessage(message));
        message.ClearSource();
        message.Documents[0].Nodes[0].Mapping = uint.MaxValue;
        using var output = new MemoryStream();
        Assert.Throws<InvalidDataException>(() => YamlProtobuf.Decode(new MemoryStream(message.ToByteArray()), output));
        Assert.Equal(0, output.Length);
        message.Major = 2;
        Assert.Throws<NotSupportedException>(() => YamlProtobuf.FromMessage(message));
    }
}
