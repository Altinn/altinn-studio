using Altinn.Studio.Cli.Upgrade.v8Tov9.IndexMigration;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class AssetsConfigGeneratorTests
{
    private static BrowserAssetsConfiguration Generate(
        string stylesheetUrl,
        string scriptUrl,
        string? org = "ttd",
        string? app = "app"
    )
    {
        var categorization = new CategorizationResult();
        categorization.Stylesheets.Add(new BrowserStylesheet { Url = stylesheetUrl });
        categorization.Scripts.Add(new BrowserScript { Url = scriptUrl });
        return new AssetsConfigGenerator(categorization, org, app).Generate();
    }

    [Theory]
    [InlineData("custom.css", "/ttd/app/custom.css")]
    [InlineData("./custom-css/styles.css?v=2", "/ttd/app/custom-css/styles.css?v=2")]
    [InlineData("../shared/custom.css", "/ttd/shared/custom.css")]
    [InlineData("/ttd/app/custom.css", "/ttd/app/custom.css")]
    [InlineData("/@ViewBag.Org/@ViewBag.App/custom.css", "/ttd/app/custom.css")]
    [InlineData("https://altinncdn.no/custom.css", "https://altinncdn.no/custom.css")]
    [InlineData("//cdn.example.com/custom.css", "//cdn.example.com/custom.css")]
    [InlineData("~/custom.css", "~/custom.css")]
    [InlineData("@frontendUrl/src/main.tsx", "@frontendUrl/src/main.tsx")]
    public void Generate_ResolvesRelativeUrlsAgainstTheAppRoot(string url, string expected)
    {
        var config = Generate(url, url);

        Assert.Equal(expected, Assert.Single(config.Stylesheets).Url);
        Assert.Equal(expected, Assert.Single(config.Scripts).Url);
    }

    [Fact]
    public void Generate_LeavesRelativeUrlsWhenTheAppIsNotKnown()
    {
        var config = Generate("custom.css", "custom.js", org: null, app: null);

        Assert.Equal("custom.css", Assert.Single(config.Stylesheets).Url);
        Assert.Equal("custom.js", Assert.Single(config.Scripts).Url);
    }
}
