using System.Text;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

public sealed class JsonFormattingTests
{
    private const string Shared = """
        "a": 1,
        "b": 2,
        "c": 3,
        "d": 4,
        "e": 5,
        "f": 6,
        "g": 7,
        """;

    [Fact]
    public void KeepsUnrelatedCompactSectionsOfTheWorkingFile()
    {
        var input = "{\r\n\"local\": [1, 2],\r\n" + Shared.ReplaceLineEndings("\r\n") + "\r\n\"old\": true\r\n}\r\n";
        var expanded = "{\n\"local\": [\n  1,\n  2\n],\n" + Shared + "\n\"new\": true\n}";
        var file = new AppFile(AppPath.Parse("page.json"), TextContent.From(input, hasBom: true).Encode());
        Assert.True(file.TryAsText(out var document));
        var edit = Assert.IsType<WorkspaceEdit.WriteFile>(document.ReplaceJson(expanded));
        Assert.NotNull(edit.Expected);
        Assert.Equal([.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(input)], edit.Expected);
        var expected = input.Replace("\"old\"", "\"new\"", StringComparison.Ordinal);
        Assert.Equal([.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(expected)], edit.Proposed);
    }

    [Fact]
    public void RepeatedCompactRowsKeepTheirSpacingWithoutUniqueLinesAroundTheEdit()
    {
        const string before = """
            {
              "rows": [
                { "type": "Input", "choices": [1, 2] },

                { "type": "Input", "choices": [1, 2] }
              ]
            }
            """;
        const string proposed = """
            {
              "rows": [
                {
                  "type": "Input",
                  "choices": [
                    1,
                    2
                  ]
                },
                {
                  "type": "Input",
                  "choices": [
                    1,
                    3
                  ]
                }
              ]
            }
            """;
        const string expected = """
            {
              "rows": [
                { "type": "Input", "choices": [1, 2] },

                { "type": "Input", "choices": [1, 3] }
              ]
            }
            """;
        Assert.Equal(expected, JsonFormatting.Preserve(before, proposed));
    }

    [Fact]
    public void ChangedMembersOnlyBorrowSpacingFromCorrespondingNestedValues()
    {
        const string before = """{"a":[1,2],"old":"x","b":[ 1, 2 ]}""";
        const string proposed = """{"b": [1, 2], "added": [3, 4], "a": [4, 5]}""";
        const string expected = """{"b": [ 1, 2 ], "added": [3, 4], "a": [4,5]}""";
        Assert.Equal(expected, JsonFormatting.Preserve(before, proposed));
    }

    [Theory]
    [InlineData("""{"x":1,"x":2}""", """{ "x": 2 }""")]
    [InlineData("""{"x":1}""", """{"x": MANUAL_CONVERSION_REQUIRED}""")]
    [InlineData("""[ 1 , 2 , ]""", """[1, 2, 3]""")]
    [InlineData("""[1/*old*/,2]""", """[1 /*new*/, 2]""")]
    [InlineData("""["a b",1]""", """["ab" /*stay*/,1.0]""")]
    [InlineData("""{"key":1}""", """{"key":/*comment*/1}""")]
    public void CannotRestorePunctuationOrAnyPartOfAToken(string before, string proposed)
    {
        Assert.Equal(proposed, JsonFormatting.Preserve(before, proposed));
    }

    [Theory]
    [InlineData("\"new name\"", "\"newname\"")]
    [InlineData("/* a b */ 1", "/* ab */ 1")]
    [InlineData("1", "2")]
    public void PreservesIntentionalChangesIncludingWhitespaceInsideValuesAndComments(string before, string after)
    {
        string Document(string value) => "{\n" + Shared + "\n\"value\": " + value + "\n}";
        Assert.Equal(Document(after), JsonFormatting.Preserve(Document(before), Document(after)));
    }
}
