using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class BrowserAssetsDocumentTests
{
    [Fact]
    public void ParsesStylesheetsAndScriptsWithAllSupportedAttributes()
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

        Assert.True(FormsBrowserAssetsDocument.TryParse(TextContent.From(json), out var document, out _));
        Assert.True(new V9BrowserAssetsParser(document).TryParse(out var assets, out _));

        Assert.True(assets.HasContent);
        var stylesheet = Assert.Single(assets.Stylesheets);
        Assert.Equal("https://example.org/app.css", stylesheet.Url);
        Assert.True(stylesheet.Crossorigin);
        Assert.Equal("sha384-abc", stylesheet.Integrity);
        Assert.Equal("print", stylesheet.Media);

        var script = Assert.Single(assets.Scripts);
        Assert.Equal("https://example.org/app.js", script.Url);
        Assert.Equal(V9BrowserScriptType.Module, script.Type);
        Assert.True(script.Async);
        Assert.True(script.Defer);
        Assert.True(script.Nomodule);
        Assert.True(script.Crossorigin);
        Assert.Equal("sha384-xyz", script.Integrity);
    }

    [Fact]
    public void MatchesEquivalentJsonRegardlessOfOrderCommentsAndTrailingCommas()
    {
        const string json = """
            // keep this comment
            { "scripts": [], "stylesheets": [ { "url": "https://example.org/app.css" } ], }
            """;
        var expected = new V9BrowserAssets([new V9BrowserStylesheet("https://example.org/app.css")], []);

        Assert.True(FormsBrowserAssetsDocument.TryParse(TextContent.From(json), out var document, out _));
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

        Assert.True(FormsBrowserAssetsDocument.TryParse(TextContent.From(json), out var document, out _));
        Assert.False(new V9BrowserAssetsParser(document).Matches(expected));
    }

    [Fact]
    public void WriterCreatesJsonThatRoundTripsThroughParserAndMatches()
    {
        Assert.True(FormsBrowserAssetsDocument.TryParse(FormsBrowserAssetsDocument.Empty, out var document, out _));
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

        Assert.True(FormsBrowserAssetsDocument.TryParse(written, out var reparsed, out _));
        var parser = new V9BrowserAssetsParser(reparsed);
        Assert.True(parser.Matches(expected));
        Assert.True(parser.TryParse(out var parsed, out _));
        Assert.Equal(expected, parsed);
    }

    [Fact]
    public void ReportsProblemsForInvalidAssetsFileEntries()
    {
        const string missingUrl = """{"stylesheets":[{}],"scripts":[]}""";
        Assert.True(FormsBrowserAssetsDocument.TryParse(TextContent.From(missingUrl), out var doc1, out _));
        Assert.False(new V9BrowserAssetsParser(doc1).TryParse(out _, out var problem1));
        Assert.Equal("/stylesheets/0/url", problem1.Path);
        Assert.Equal(AppFileProblemKind.Missing, problem1.Kind);

        const string badType = """{"stylesheets":[],"scripts":[{"url":"a.js","type":"text/javascript"}]}""";
        Assert.True(FormsBrowserAssetsDocument.TryParse(TextContent.From(badType), out var doc2, out _));
        Assert.False(new V9BrowserAssetsParser(doc2).TryParse(out _, out var problem2));
        Assert.Equal("/scripts/0/type", problem2.Path);
        Assert.Equal(AppFileProblemKind.WrongType, problem2.Kind);
    }
}
