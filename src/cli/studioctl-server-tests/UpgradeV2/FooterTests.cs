using System.Text.Json;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.Frontend3To4;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class FooterTests
{
    [Fact]
    public async Task NewFooterIncludesAccessibilityLink()
    {
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(AppPaths.LayoutSets, "{}"), new Footer());
        using var footer = JsonDocument.Parse(run.Text(AppPaths.Footer));
        var item = Assert.Single(footer.RootElement.GetProperty("footer").EnumerateArray());
        Assert.Equal("Link", item.GetProperty("type").GetString());
        Assert.Equal("information", item.GetProperty("icon").GetString());
        Assert.Equal("general.accessibility", item.GetProperty("title").GetString());
        Assert.Equal("general.accessibility_url", item.GetProperty("target").GetString());
    }

    [Fact]
    public async Task OnlyMatchingLinksChange()
    {
        const string input = """
            {"footer":[
                {"type":"Link","target":"https://www.altinn.no/om-altinn/tilgjengelighet/"},
                {"type":"Text","target":"https://www.altinn.no/om-altinn/tilgjengelighet/"},
                {"type":"Link","target":"other"},
                {"type":"Link","target":"general.accessibility_url"}
            ]}
            """;
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(AppPaths.Footer, input), new Footer());
        Assert.Equal(
            input.Replace(
                "\"Link\",\"target\":\"https://www.altinn.no/om-altinn/tilgjengelighet/",
                "\"Link\",\"target\":\"general.accessibility_url",
                StringComparison.Ordinal
            ),
            run.Text(AppPaths.Footer)
        );
        Assert.Equal("footer.accessibility", Assert.Single(run.Findings).Code);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"footer":true}""")]
    public async Task MissingListWarns(string text)
    {
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(AppPaths.Footer, text), new Footer());
        Assert.Equal("footer.invalid", Assert.Single(run.Findings).Code);
        Assert.Equal(text, run.Text(AppPaths.Footer));
    }

    [Fact]
    public async Task NoUiFolderFails()
    {
        var run = await UpgradeRun.Of(TestApp.Empty(), new Footer());
        Assert.Equal("checkout.missingUi", Assert.Single(run.Findings).Code);
    }
}
