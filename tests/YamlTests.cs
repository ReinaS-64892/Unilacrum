// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Unilacrum.Yaml;
using Xunit;

public class YamlTests
{
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void KeepsUnityHeadersAndOriginalLexemes(string newline)
    {
        var source = "\uFEFF" + """
            %YAML 1.1
            %TAG !u! tag:unity3d.com,2011:
            --- !u!1 &9223372036854775807
            GameObject:
              m_Name: "照明💡"
              unknown: 0x3f800000
              unknown: '001'
            --- !u!114 &-883 stripped
            MonoBehaviour:
              values:
              - {fileID: 0}
            """.ReplaceLineEndings(newline);
        using var data = new MemoryStream(Encoding.UTF8.GetBytes(source));
        var file = UnityYamlFile.Read(data);
        Assert.True(data.CanRead);
        Assert.Equal(source, file.Source);
        Assert.Equal(2, file.Documents.Count);
        var first = file.Documents[0];
        Assert.Equal(1, first.ClassId);
        Assert.Equal(long.MaxValue, first.FileId);
        var map = Assert.IsType<YamlMapping>(Assert.IsType<YamlMapping>(first.Root).Values("GameObject").Single());
        Assert.Equal(new[] { "0x3f800000", "'001'" }, map.Values("unknown").Select(file.Raw));
        var (offset, length) = file.Utf8Range(map.Values("unknown").Last());
        Assert.Equal("'001'", Encoding.UTF8.GetString(data.ToArray(), offset, length));
        var last = file.Documents[1];
        Assert.Equal(-883, last.FileId);
        Assert.True(last.Stripped);
        Assert.Equal(114, last.ClassId);
        Assert.Equal(9, last.Root.Line);
    }

    [Theory]
    [InlineData("--- !u!4 &1\nA: {}\n--- !u!1 &1\nB: {}")]
    [InlineData("--- !u!4 &9223372036854775808\nA: {}")]
    [InlineData("--- !u!4 &0\nA: {}")]
    [InlineData("--- !u!4 &10 invalid\nA: {}")]
    [InlineData("bad: [broken")]
    [InlineData("bad: &a [*a]")]
    public void RejectsInvalidOrAmbiguousInput(string source)
    {
        Assert.Throws<InvalidDataException>(() => UnityYamlFile.Parse(source));
    }

    [Fact]
    public void PlainYamlAndBlockScalarsAreNotUnityHeaders()
    {
        var file = UnityYamlFile.Parse("name: |\n  --- !u!4 &12\n  {fileID: 1}\n");
        var doc = Assert.Single(file.Documents);
        Assert.Null(doc.ClassId);
        var map = Assert.IsType<YamlMapping>(doc.Root);
        Assert.Contains("!u!4", Assert.IsType<YamlScalar>(map.Values("name").Single()).Value);
    }
}
