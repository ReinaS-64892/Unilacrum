// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Unilacrum.Prefabs;
using Unilacrum.Yaml;
using Xunit;

public class UnityImportReaderTests
{
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void FastImportMatchesAllWireFields(string newline)
    {
        var source = """
            %YAML 1.1
            %TAG !u! tag:unity3d.com,2011:
            --- !u!1 &9223372036854775807
            GameObject:
              m_Name: "照明💡"
              duplicate: '001'
              duplicate: 0x3f800000
              empty:
              quoted: ""
              values: [0, {}, [], null, {x: 1, y: -2}]
              target: {fileID: -5, guid: 21b5f945baf778e5338d4cfc6cbbdc12, type: 3}
              edits:
              - propertyPath: a.Array.data[0]
                value:
                objectReference: {fileID: 0}
            --- !u!4 &-5 stripped
            Transform:
              m_PrefabInstance: {fileID: 123}
            """.ReplaceLineEndings(newline);
        var bytes = Encoding.UTF8.GetBytes((newline == "\r\n" ? "\uFEFF" : "") + source);
        var fast = UnityImportReader.TryRead(bytes);
        Assert.NotNull(fast);
        Assert.Equal(YamlProtobuf.ToMessage(UnityYamlFile.Parse(source), false), YamlProtobuf.ToMessage(fast, false));
    }

    [Theory]
    [InlineData("--- !u!4 &1\nA: {}\n--- !u!1 &1\nB: {}")]
    [InlineData("--- !u!4 &0\nA: {}")]
    [InlineData("--- !u!4 &1\nA: &a [*a]")]
    [InlineData("--- !u!4 &1\nA: [broken")]
    public void InvalidInputStillFails(string source)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(source));
        Assert.Throws<InvalidDataException>(() => new YamlAssetCache(false).ReadDocuments(input));
    }

    [Theory]
    [InlineData("fileFormatVersion: 2\nguid: xyz")]
    [InlineData("--- !u!1 &1\nName: |\n  hello\n  world\n")]
    public void FullParserHandlesOtherSyntax(string source)
    {
        var bytes = Encoding.UTF8.GetBytes(source);
        Assert.Null(UnityImportReader.TryRead(bytes));
        Assert.Equal(YamlProtobuf.ToMessage(UnityYamlFile.Parse(source), false),
            new YamlAssetCache(false).ReadDocuments(new MemoryStream(bytes)));
    }
}
