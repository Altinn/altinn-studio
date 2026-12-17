using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class BrowserAssetsDocumentTests
{
    [Fact]
    public void WritesStylesheetsAndScriptsWithAllSupportedAttributes()
    {
        const string json = """
            {
              "stylesheets": [
                { "url": "https://example.org/app.css", "crossorigin": true, "integrity": "sha384-abc", "media": "print" }
              ],
              "scripts": [
                {
                  "url": "https://example.org/app.js",
                  "type": "module",
                  "async": true,
                  "defer": true,
                  "nomodule": true,
                  "crossorigin": true,
                  "integrity": "sha384-xyz"
                }
              ]
            }
            """;

        var assets = new V9BrowserAssets(
            [new V9BrowserStylesheet("https://example.org/app.css", true, "sha384-abc", "print")],
            [
                new V9BrowserScript(
                    "https://example.org/app.js",
                    V9BrowserScriptType.Module,
                    true,
                    true,
                    true,
                    true,
                    "sha384-xyz"
                ),
            ]
        );
        Assert.True(
            FormsBrowserAssetsDocument.TryParse(FormsBrowserAssetsDocument.Empty.Encode(), out var document, out _)
        );
        var edit = document.Edit();
        new V9BrowserAssetsWriter(edit).SetAssets(assets);
        Assert.True(FormsBrowserAssetsDocument.TryParse(TextContent.From(json).Encode(), out var expected, out _));
        Assert.True(FormsBrowserAssetsDocument.TryParse(edit.ToContent().Encode(), out var written, out _));
        Assert.True(AppFileJson.SameValue(expected.Root, written.Root));
    }

    [Fact]
    public void MatchesEquivalentJsonRegardlessOfOrderCommentsAndTrailingCommas()
    {
        const string json = """
            // keep this comment
            { "scripts": [], "stylesheets": [ { "url": "https://example.org/app.css" } ], }
            """;
        var expected = new V9BrowserAssets([new V9BrowserStylesheet("https://example.org/app.css")], []);

        Assert.True(FormsBrowserAssetsDocument.TryParse(TextContent.From(json).Encode(), out var document, out _));
        Assert.True(new V9BrowserAssetsParser(document).Matches(expected));
    }

    [Theory]
    [InlineData("""{"stylesheets":[{"url":"https://example.org/other.css"}],"scripts":[]}""")]
    [InlineData("""{"stylesheets":[{"url":"https://example.org/app.css"}],"scripts":[],"custom":true}""")]
    [InlineData("""{"stylesheets":[{"url":"https://example.org/app.css"}],"scripts":[],"scripts":[]}""")]
    [InlineData("""{"stylesheets":[{"url":"https://example.org/app.css"}]}""")]
    [InlineData("""{"stylesheets":[{"url":"https://example.org/app.css","crossorigin":false}],"scripts":[]}""")]
    public void RejectsDifferentExtraOrRepeatedPropertiesInMatches(string json)
    {
        var expected = new V9BrowserAssets([new V9BrowserStylesheet("https://example.org/app.css")], []);

        Assert.True(FormsBrowserAssetsDocument.TryParse(TextContent.From(json).Encode(), out var document, out _));
        Assert.False(new V9BrowserAssetsParser(document).Matches(expected));
    }

    [Fact]
    public void WriterCreatesJsonThatRoundTripsThroughParserAndMatches()
    {
        Assert.True(
            FormsBrowserAssetsDocument.TryParse(FormsBrowserAssetsDocument.Empty.Encode(), out var document, out _)
        );
        var expected = new V9BrowserAssets(
            [
                new V9BrowserStylesheet("https://example.org/a.css"),
                new V9BrowserStylesheet(
                    "https://example.org/b.css",
                    crossorigin: true,
                    integrity: "sha256-1",
                    media: "print"
                ),
            ],
            [
                new V9BrowserScript(
                    "https://example.org/a.js",
                    type: V9BrowserScriptType.Module,
                    isAsync: true,
                    defer: false,
                    nomodule: false,
                    crossorigin: true,
                    integrity: "sha256-2"
                ),
            ]
        );

        var edit = document.Edit();
        new V9BrowserAssetsWriter(edit).SetAssets(expected);
        var written = edit.ToContent();

        Assert.True(FormsBrowserAssetsDocument.TryParse(written.Encode(), out var reparsed, out _));
        var parser = new V9BrowserAssetsParser(reparsed);
        Assert.True(parser.Matches(expected));
    }
}
