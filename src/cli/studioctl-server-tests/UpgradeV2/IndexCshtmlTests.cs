using System.Text;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class IndexCshtmlTests
{
    private const string Index = "App/views/Home/Index.cshtml";
    private const string Config = "App/config/assets.json";
    private const string Styles = "App/wwwroot/custom-css/styles.css";
    private const string HostedScript =
        """<script src="https://altinncdn.no/toolkits/altinn-app-frontend/4/altinn-app-frontend.js"></script>""";
    private const string HostedStylesheet =
        """<link rel="stylesheet" href="https://altinncdn.no/toolkits/altinn-app-frontend/4/altinn-app-frontend.css">""";
    private const string LocalScript = """<script src="http://localhost:8080/altinn-app-frontend.js"></script>""";
    private const string LocalStylesheet =
        """<link rel="stylesheet" href="https://localhost/altinn-app-frontend.css">""";
    private const string Markup = """
        <!doctype html>
        <html lang="nb">
          <head>
            <link rel="stylesheet" href="https://example.org/app.css">
            <style>.custom { color: red; }</style>
          </head>
          <body></body>
        </html>
        """;

    [Fact]
    public async Task IsQuietWhenNoIndexExists()
    {
        var run = await UpgradeRun.Of(TestApp.Empty(), new IndexCshtml());

        Assert.Equal(StepStatus.Completed, run.Step("app.indexCshtml").Status);
        Assert.Empty(run.Findings);
    }

    [Theory]
    [InlineData(HostedScript, "CSS")]
    [InlineData(LocalScript, "CSS")]
    [InlineData(HostedStylesheet, "JS")]
    [InlineData(LocalStylesheet, "JS")]
    [InlineData(
        HostedScript + """<link rel="stylesheet" href="https://altinncdn.no/fonts/altinn-din/altinn-din.css">""",
        "CSS"
    )]
    [InlineData(LocalStylesheet + """<script src="https://example.org/altinn-app-frontend.js"></script>""", "JS")]
    public async Task PartialFrameworkPairKeepsIndexAndIdentifiesMissingAsset(string elements, string missing)
    {
        var app = TestApp.Empty().WithFile(Index, $"""<html lang="nb"><head>{elements}</head></html>""");

        var run = await UpgradeRun.Of(app, new IndexCshtml());

        var step = run.Step("app.indexCshtml");
        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Empty(step.ChangedFiles);
        var finding = Assert.Single(step.Findings);
        Assert.Equal("assets.reviewIndex", finding.Code);
        var present = missing == "CSS" ? "JS" : "CSS";
        Assert.Contains($"Framework {present} ", finding.Message, StringComparison.Ordinal);
        Assert.Contains($"but framework {missing} ", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData(HostedScript + HostedStylesheet)]
    [InlineData(LocalScript + LocalStylesheet)]
    [InlineData(LocalScript + HostedStylesheet)]
    [InlineData(HostedScript + LocalStylesheet)]
    public async Task CompleteOrAbsentFrameworkPairOnlyRetiresIndex(string elements)
    {
        var app = TestApp.Empty().WithFile(Index, $"""<html lang="nb"><head>{elements}</head></html>""");

        var run = await UpgradeRun.Of(app, new IndexCshtml());

        var step = run.Step("app.indexCshtml");
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal([AppPath.Parse(Index)], step.ChangedFiles);
        Assert.Null(run.Result.Find(AppPath.Parse(Index)));
        Assert.Null(run.Result.Find(AppPath.Parse(Config)));
        Assert.Equal("assets.removedIndex", Assert.Single(step.Findings).Code);
    }

    [Theory]
    [InlineData("""<link rel="stylesheet">""")]
    [InlineData("<script></script>")]
    public async Task MissingAssetSourceKeepsIndexForManualReview(string element)
    {
        var app = TestApp.Empty().WithFile(Index, $"""<html lang="nb"><head>{element}</head></html>""");

        var run = await UpgradeRun.Of(app, new IndexCshtml());

        var step = run.Step("app.indexCshtml");
        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Empty(step.ChangedFiles);
        var finding = Assert.Single(step.Findings);
        Assert.Equal("assets.reviewIndex", finding.Code);
        Assert.Contains("unexpected elements", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidUtf8RetainsTheIndexAndTheSourceReason()
    {
        var snapshot = AppSnapshot.Create([
            KeyValuePair.Create(AppPath.Parse(Index), new AppFileContent(() => [0xff, 0x01])),
        ]);

        var run = await UpgradeRun.Of(snapshot, new IndexCshtml());

        var step = run.Step("app.indexCshtml");
        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Empty(step.ChangedFiles);
        var finding = Assert.Single(step.Findings);
        Assert.Equal("assets.reviewIndex", finding.Code);
        Assert.Contains("UTF-8", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RazorDirectivesKeepLocationsAndLocalExcerptsInOrder()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Index,
                """
                @Html.Render("private-value")
                @if (enabled) {
                  @{ Call(); }
                }
                """
            );

        var run = await UpgradeRun.Of(app, new IndexCshtml());

        var step = run.Step("app.indexCshtml");
        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Empty(step.ChangedFiles);
        var finding = Assert.Single(step.Findings);
        Assert.Equal("assets.reviewIndex", finding.Code);
        Assert.Equal([1, 2, 3], finding.Evidence.Select(site => site.Line).Order());
        Assert.Contains("@if", finding.Message, StringComparison.Ordinal);
        Assert.Contains("@Html.", finding.Message, StringComparison.Ordinal);
        Assert.Contains("@{", finding.Message, StringComparison.Ordinal);
        Assert.Contains("private-value", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InlineExtractionPreservesUnknownScriptsAndOnlyStripsKnownBoilerplate()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Index,
                """
                <html lang="nb">
                  <head>
                    <style>html, body { height: 100%; }</style>
                    <style>html, body { height: 100%; } .custom { color: green; }</style>
                  </head>
                  <body>
                    <script>function loadScript() { window.org = "ttd"; window.app = "test"; }</script>
                    <script>loadScript();</script>
                    <script>window.org = "ttd"; window.extra = 3;</script>
                    <script>function loadScript() { window.org = "ttd"; custom(); }</script>
                    <script>not valid JS {</script>
                  </body>
                </html>
                """
            );

        var run = await UpgradeRun.Of(app, new IndexCshtml());

        var step = run.Step("app.indexCshtml");
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(
            ["assets.extractedStyles", "assets.extractedScripts", "assets.removedIndex"],
            step.Findings.Select(f => f.Code)
        );
        Assert.Equal(
            [
                "App/wwwroot/custom-js/script-0.js",
                "App/wwwroot/custom-js/script-1.js",
                "App/wwwroot/custom-js/script-2.js",
            ],
            step.Findings[1].Evidence.Select(site => site.Path.Value)
        );
        Assert.Equal(".custom { color: green; }", run.Text(Styles));
        Assert.Equal("window.extra = 3;", run.Text("App/wwwroot/custom-js/script-0.js"));
        Assert.Equal(
            """function loadScript() { window.org = "ttd"; custom(); }""",
            run.Text("App/wwwroot/custom-js/script-1.js")
        );
        Assert.Equal("not valid JS {", run.Text("App/wwwroot/custom-js/script-2.js"));
        Assert.Null(run.Result.Find(AppPath.Parse(Index)));
    }

    [Theory]
    [InlineData("html, body { height: 100%; } html, body { height: 100%; }")]
    [InlineData("html, body { height: 100%; } .custom {")]
    public async Task InexactTemplateWithoutAnExtractableStyleKeepsIndex(string css)
    {
        var app = TestApp.Empty().WithFile(Index, $"""<html lang="nb"><head><style>{css}</style></head></html>""");

        var run = await UpgradeRun.Of(app, new IndexCshtml());

        Assert.Equal(StepStatus.Manual, run.Step("app.indexCshtml").Status);
        Assert.Empty(run.Step("app.indexCshtml").ChangedFiles);
    }

    [Theory]
    [InlineData("""{"stylesheets":[{"url":"https://example.org/other.css"}],"scripts":[]}""")]
    [InlineData("""{"stylesheets":[{"url":"https://example.org/app.css"}],"scripts":[],"custom":true}""")]
    [InlineData("""{"stylesheets":[{"url":"https://example.org/app.css"}],"scripts":[],"scripts":[]}""")]
    public async Task AConflictPreservesTheIndexAndCustomAssetsWithoutExtractingFiles(string existing)
    {
        var app = TestApp.Empty().WithFile(Index, Markup).WithFile(Config, existing);

        var run = await UpgradeRun.Of(app, new IndexCshtml());

        var step = run.Step("app.indexCshtml");
        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Empty(step.ChangedFiles);
        var finding = Assert.Single(step.Findings);
        Assert.Equal("assets.conflict", finding.Code);
        Assert.Equal(FindingKind.Manual, finding.Kind);
        Assert.Contains(finding.Evidence, e => e.Path.Value == Index);
        Assert.Contains(finding.Evidence, e => e.Path.Value == Config);
        Assert.Equal(existing, run.Text(Config));
        Assert.Equal(Markup, run.Text(Index));
        Assert.Null(run.Result.Find(AppPath.Parse(Styles)));
    }

    [Fact]
    public async Task UnreadableExistingAssetsBlocksMigrationWithoutExtractingFiles()
    {
        var brokenJson = TestApp.Empty().WithFile(Index, Markup).WithFile(Config, "broken");
        var runJson = await UpgradeRun.Of(brokenJson, new IndexCshtml());
        Assert.Equal(StepStatus.Blocked, runJson.Step("app.indexCshtml").Status);
        Assert.Equal("file.unreadable", Assert.Single(runJson.Step("app.read").Findings).Code);
        Assert.Equal(Markup, runJson.Text(Index));
        Assert.Null(runJson.Result.Find(AppPath.Parse(Styles)));

        var badUtf8 = AppSnapshot.Create([
            KeyValuePair.Create(AppPath.Parse(Index), new AppFileContent(() => Encoding.UTF8.GetBytes(Markup))),
            KeyValuePair.Create(AppPath.Parse(Config), new AppFileContent(() => [0xff, 0x01])),
        ]);
        var runUtf8 = await UpgradeRun.Of(badUtf8, new IndexCshtml());
        Assert.Equal(StepStatus.Blocked, runUtf8.Step("app.indexCshtml").Status);
        Assert.Equal("file.unreadable", Assert.Single(runUtf8.Step("app.read").Findings).Code);
        Assert.Null(runUtf8.Result.Find(AppPath.Parse(Styles)));
    }

    [Fact]
    public async Task EquivalentAssetsKeepCommentsAndFormattingAndAreNotWrittenAgain()
    {
        const string text = """
            // keep this comment
            { "scripts": [], "stylesheets": [ { "url": "https://example.org/app.css" } ], }
            """;
        byte[] existing = [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(text)];
        var snapshot = AppSnapshot.Create([
            KeyValuePair.Create(AppPath.Parse(Index), new AppFileContent(() => Encoding.UTF8.GetBytes(Markup))),
            KeyValuePair.Create(AppPath.Parse(Config), new AppFileContent(() => existing)),
        ]);

        var run = await UpgradeRun.Of(snapshot, new IndexCshtml());

        var step = run.Step("app.indexCshtml");
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.DoesNotContain(AppPath.Parse(Config), step.ChangedFiles);
        Assert.Equal("assets.matchingConfig", step.Findings[0].Code);
        Assert.Equal(existing, run.Result.Find(AppPath.Parse(Config))?.Content.Bytes.ToArray());
        Assert.Contains(".custom", run.Text(Styles), StringComparison.Ordinal);
        Assert.Null(run.Result.Find(AppPath.Parse(Index)));
    }

    [Fact]
    public async Task InterruptedApplicationDoesNotDuplicateTheExtractedStyleOrOverwriteAnExistingFile()
    {
        var app = TestApp.Empty().WithFile(Index, Markup).WithFile(Styles, "custom");

        var first = await UpgradeRun.Of(app, new IndexCshtml());

        var step = first.Step("app.indexCshtml");
        Assert.Equal("assets.generatedConfig", step.Findings[0].Code);
        Assert.Equal("App/wwwroot/custom-css/styles-1.css", Assert.Single(step.Findings[1].Evidence).Path.Value);
        Assert.Equal("custom", first.Text(Styles));
        Assert.Contains(".custom", first.Text("App/wwwroot/custom-css/styles-1.css"), StringComparison.Ordinal);
        Assert.Contains("https://example.org/app.css", first.Text(Config), StringComparison.Ordinal);

        // Simulate a resumed run where assets.json and styles-1.css were already written before Index.cshtml was deleted.
        var resumedApp = TestApp
            .Empty()
            .WithFile(Index, Markup)
            .WithFile(Styles, "custom")
            .WithFile("App/wwwroot/custom-css/styles-1.css", first.Text("App/wwwroot/custom-css/styles-1.css"))
            .WithFile(Config, first.Text(Config));

        var resumed = await UpgradeRun.Of(resumedApp, new IndexCshtml());

        var resumedStep = resumed.Step("app.indexCshtml");
        Assert.Equal(StepStatus.Completed, resumedStep.Status);
        Assert.Equal([AppPath.Parse(Index)], resumedStep.ChangedFiles);
        Assert.Null(resumed.Result.Find(AppPath.Parse(Index)));
    }

    [Fact]
    public async Task ReplacesViewBagOrgAndAppPlaceholdersFromMetadata()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/config/applicationmetadata.json", """{ "id": "ttd/my-app" }""")
            .WithFile(
                Index,
                """
                <html lang="nb">
                  <head>
                    <link rel="stylesheet" href="/@ViewBag.Org/@ViewBag.App/custom.css" media="print" crossorigin>
                    <script src="/@ViewBag.Org/@ViewBag.App/extra.js" type="module" defer></script>
                  </head>
                  <body></body>
                </html>
                """
            );

        var run = await UpgradeRun.Of(app, new IndexCshtml());

        Assert.Equal(StepStatus.Completed, run.Step("app.indexCshtml").Status);
        var assets = run.Text(Config);
        Assert.Contains("\"/ttd/my-app/custom.css\"", assets, StringComparison.Ordinal);
        Assert.Contains("\"/ttd/my-app/extra.js\"", assets, StringComparison.Ordinal);
        Assert.Contains("\"media\": \"print\"", assets, StringComparison.Ordinal);
        Assert.Contains("\"crossorigin\": true", assets, StringComparison.Ordinal);
        Assert.Contains("\"type\": \"module\"", assets, StringComparison.Ordinal);
        Assert.Contains("\"defer\": true", assets, StringComparison.Ordinal);
    }
}
