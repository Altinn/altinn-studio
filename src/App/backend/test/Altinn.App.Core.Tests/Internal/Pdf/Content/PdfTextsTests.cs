using System.Text.RegularExpressions;
using Altinn.App.Core.Internal.Pdf.Content;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Tests.TestUtils;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

public partial class PdfTextsTests
{
    [Theory]
    [InlineData("nb")]
    [InlineData("nn")]
    [InlineData("en")]
    public async Task Texts_AreTheSameAsTheFrontends(string language)
    {
        string file = Path.Join(
            TestAttributeHelper.CommonExpressionTestsPath(),
            "..",
            "ts",
            "language",
            "src",
            "texts",
            $"{language}.ts"
        );
        Dictionary<string, string> frontend = TextInTypeScript()
            .Matches(await File.ReadAllTextAsync(file))
            .ToDictionary(text => text.Groups["key"].Value, text => text.Groups["value"].Value.Replace("\\'", "'"));

        Assert.All(PdfTexts.All, text => Assert.Equal(frontend.GetValueOrDefault(text.Key), Get(text.Texts, language)));
    }

    private static string Get(LocalizedText texts, string language) =>
        language switch
        {
            "nn" => texts.Nn,
            "en" => texts.En,
            _ => texts.Nb,
        };

    [GeneratedRegex(@"'(?<key>[\w.]+)':\s*(?<quote>['""])(?<value>(?:\\.|(?!\k<quote>).)*)\k<quote>")]
    private static partial Regex TextInTypeScript();
}
