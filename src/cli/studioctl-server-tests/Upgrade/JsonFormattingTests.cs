using System.Text;
using Altinn.Studio.Cli.Upgrade;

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
        var edit = Utf8TextFile.ReplaceJson("page.json", expanded, input, hadBom: true);
        Assert.NotNull(edit.Expected);
        Assert.NotNull(edit.Proposed);
        Assert.Equal([.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(input)], edit.Expected);
        var expected = input.Replace("\"old\"", "\"new\"", StringComparison.Ordinal);
        Assert.Equal([.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(expected)], edit.Proposed);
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
