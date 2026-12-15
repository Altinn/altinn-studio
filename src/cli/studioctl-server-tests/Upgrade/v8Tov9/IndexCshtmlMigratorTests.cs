using System.Text;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9.IndexMigration;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class IndexCshtmlMigratorTests : IDisposable
{
    private const string Index = "views/Home/Index.cshtml";
    private const string Config = "config/assets.json";
    private const string Styles = "wwwroot/custom-css/styles.css";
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
    private readonly TempAppFolder _app = new();

    public IndexCshtmlMigratorTests() => _app.Write(Index, Markup);

    public void Dispose() => _app.Dispose();

    private Task<MigrationResult> Plan() =>
        new IndexCshtmlMigrator(_app.Root).Plan(TestContext.Current.CancellationToken);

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
        _app.Write(Index, $"""<html lang="nb"><head>{elements}</head></html>""");

        var plan = await Plan();

        Assert.Equal(MigrationStatus.Manual, plan.Status);
        Assert.Empty(plan.Edits);
        var finding = Assert.Single(plan.Findings);
        Assert.Equal("assets.reviewIndex", finding.Code);
        var present = missing == "CSS" ? "JS" : "CSS";
        var message = Assert.Single(plan.Messages).Text;
        Assert.Contains($"Framework {present} ", message, StringComparison.Ordinal);
        Assert.Contains($"but framework {missing} ", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData(HostedScript + HostedStylesheet)]
    [InlineData(LocalScript + LocalStylesheet)]
    [InlineData(LocalScript + HostedStylesheet)]
    [InlineData(HostedScript + LocalStylesheet)]
    public async Task CompleteOrAbsentFrameworkPairOnlyRetiresIndex(string elements)
    {
        _app.Write(Index, $"""<html lang="nb"><head>{elements}</head></html>""");

        var plan = await Plan();

        Assert.Equal(MigrationStatus.Completed, plan.Status);
        Assert.Empty(plan.Edits.OfType<WorkspaceEdit.WriteFile>());
        var deletion = Assert.Single(plan.Edits.OfType<WorkspaceEdit.DeleteFile>());
        Assert.Equal(Path.GetFullPath(Path.Join(_app.Root, "App", Index)), deletion.Path);
        Assert.Equal(
            [
                new WorkspaceEdit.DeleteEmptyDirectory(Path.GetFullPath(Path.Join(_app.Root, "App/views/Home"))),
                new WorkspaceEdit.DeleteEmptyDirectory(Path.GetFullPath(Path.Join(_app.Root, "App/views"))),
            ],
            plan.Edits.OfType<WorkspaceEdit.DeleteEmptyDirectory>()
        );
    }

    [Theory]
    [InlineData("""<link rel="stylesheet">""")]
    [InlineData("<script></script>")]
    public async Task MissingAssetSourceKeepsIndexForManualReview(string element)
    {
        _app.Write(Index, $"""<html lang="nb"><head>{element}</head></html>""");

        var plan = await Plan();

        Assert.Equal(MigrationStatus.Manual, plan.Status);
        Assert.Empty(plan.Edits);
        Assert.Equal("assets.reviewIndex", Assert.Single(plan.Findings).Code);
        Assert.Contains("unexpected elements", Assert.Single(plan.Messages).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidUtf8RetainsTheIndexAndTheSourceReason()
    {
        _app.WriteBytes(Index, [0xff, 0x01]);

        var plan = await Plan();

        Assert.Equal(MigrationStatus.Manual, plan.Status);
        Assert.Empty(plan.Edits);
        Assert.Equal("assets.reviewIndex", Assert.Single(plan.Findings).Code);
        Assert.Contains("UTF-8", Assert.Single(plan.Todos), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RazorDirectivesKeepLocationsAndLocalExcerptsInTheOrderShownByTheCli()
    {
        _app.Write(
            Index,
            """
            @Html.Render("private-value")
            @if (enabled) {
              @{ Call(); }
            }
            """
        );

        var plan = await Plan();

        Assert.Equal(MigrationStatus.Manual, plan.Status);
        Assert.Empty(plan.Edits);
        var action = Assert.Single(plan.Findings);
        Assert.Equal("assets.reviewIndex", action.Code);
        Assert.Equal([1, 2, 3], action.Evidence.Select(site => site.Line).Order());
        Assert.Contains("@if", action.Message, StringComparison.Ordinal);
        Assert.Contains("@Html.", action.Message, StringComparison.Ordinal);
        Assert.Contains("@{", action.Message, StringComparison.Ordinal);
        Assert.Contains("private-value", action.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InspectSourceAgreesWithPlanOnManualBlock()
    {
        _app.Write(Config, "{}");

        var planned = Assert.Single((await Plan()).Findings);
        var inspected = Assert.Single(
            await IndexCshtmlMigrator.InspectSource(_app.App, TestContext.Current.CancellationToken)
        );

        Assert.Equal(UpgradeFindingKind.Manual, inspected.Kind);
        Assert.Equal(planned.Code, inspected.Code);
        Assert.Equal(planned.Message, inspected.Message);
        Assert.Equal(planned.Evidence, inspected.Evidence);
    }

    [Fact]
    public async Task InlineExtractionPreservesUnknownScriptsAndOnlyStripsKnownBoilerplate()
    {
        _app.Write(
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

        var result = await Plan();

        Assert.Equal(MigrationStatus.Completed, result.Status);
        Assert.Equal(
            ["assets.extractedStyles", "assets.extractedScripts", "assets.removedIndex"],
            result.Findings.Select(finding => finding.Code)
        );
        Assert.Equal(
            [
                "App/wwwroot/custom-js/script-0.js",
                "App/wwwroot/custom-js/script-1.js",
                "App/wwwroot/custom-js/script-2.js",
            ],
            result.Findings[1].Evidence.Select(site => site.Path)
        );
        UpgradeWorkspace.ApplyDirect(result.Edits);
        Assert.Equal(".custom { color: green; }", _app.Read(Styles));
        Assert.Equal("window.extra = 3;", _app.Read("wwwroot/custom-js/script-0.js"));
        Assert.Equal(
            """function loadScript() { window.org = "ttd"; custom(); }""",
            _app.Read("wwwroot/custom-js/script-1.js")
        );
        Assert.Equal("not valid JS {", _app.Read("wwwroot/custom-js/script-2.js"));
    }

    [Theory]
    [InlineData("html, body { height: 100%; } html, body { height: 100%; }")]
    [InlineData("html, body { height: 100%; } .custom {")]
    public async Task InexactTemplateWithoutAnExtractableStyleKeepsIndex(string css)
    {
        _app.Write(Index, $"""<html lang="nb"><head><style>{css}</style></head></html>""");

        var result = await Plan();

        Assert.Equal(MigrationStatus.Manual, result.Status);
        Assert.Empty(result.Edits);
    }

    [Theory]
    [InlineData("""{"stylesheets":[{"url":"https://example.org/other.css"}],"scripts":[]}""")]
    [InlineData("""{"stylesheets":[{"url":"https://example.org/app.css"}],"scripts":[],"custom":true}""")]
    [InlineData("""{"stylesheets":[{"url":"https://example.org/app.css"}],"scripts":[],"scripts":[]}""")]
    [InlineData("broken")]
    public async Task AConflictPreservesTheIndexAndCustomAssetsWithoutExtractingFiles(string existing)
    {
        _app.Write(Config, existing);

        var result = await Plan();

        Assert.Equal(MigrationStatus.Manual, result.Status);
        Assert.Empty(result.Edits);
        var finding = Assert.Single(result.Findings);
        Assert.Equal("assets.conflict", finding.Code);
        Assert.True(finding.RequiresManualWork);
        Assert.Contains(finding.Evidence, e => e.Path == "App/" + Index);
        Assert.Contains(finding.Evidence, e => e.Path == "App/" + Config);
        Assert.Equal(existing, _app.Read(Config));
        Assert.Equal(Markup, _app.Read(Index));
        Assert.False(Directory.Exists(Path.Join(_app.Root, "App", "wwwroot")));
    }

    [Fact]
    public async Task AssetConflictsDistinguishDirectoriesAndDifferentOrUnreadableFiles()
    {
        var generated = new BrowserAssetsConfiguration
        {
            Stylesheets = [new() { Url = "https://example.org/app.css" }],
        };
        var path = _app.Write(Config, "{}");
        Assert.Equal(
            AssetsConflictKind.DifferentContent,
            AssetsConfigGenerator.CheckExisting("{}"u8.ToArray(), generated)?.Kind
        );
        await AssertConflict();
        _app.Write(Config, "broken");
        Assert.Equal(
            AssetsConflictKind.InvalidJson,
            AssetsConfigGenerator.CheckExisting("broken"u8.ToArray(), generated)?.Kind
        );
        await AssertConflict();
        _app.WriteBytes(Config, [0xff, 0x01]);
        Assert.Equal(
            AssetsConflictKind.InvalidEncoding,
            AssetsConfigGenerator.CheckExisting([0xff, 0x01], generated)?.Kind
        );
        await AssertConflict();
        File.Delete(path);
        Directory.CreateDirectory(path);
        await AssertConflict();

        async Task AssertConflict()
        {
            var result = await Plan();
            Assert.Equal(MigrationStatus.Manual, result.Status);
            Assert.Empty(result.Edits);
            Assert.Equal("assets.conflict", Assert.Single(result.Findings).Code);
        }
    }

    [Fact]
    public async Task EquivalentAssetsKeepCommentsAndFormattingAndAreNotWrittenAgain()
    {
        const string text = """
            // keep this comment
            { "scripts": [], "stylesheets": [ { "url": "https://example.org/app.css" } ], }
            """;
        byte[] existing = [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(text)];
        var config = Path.GetFullPath(_app.WriteBytes(Config, existing));

        var plan = await Plan();
        Assert.Equal(MigrationStatus.Completed, plan.Status);
        Assert.DoesNotContain(plan.Edits, edit => edit.Path == config);
        Assert.Equal(Markup, _app.Read(Index));
        UpgradeWorkspace.ApplyDirect(plan.Edits);

        Assert.Equal("assets.matchingConfig", plan.Findings[0].Code);
        Assert.Equal(existing, _app.ReadBytes(Config));
        Assert.Contains(".custom", _app.Read(Styles), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Join(_app.Root, "App", Index)));
        var repeat = await Plan();
        Assert.Empty(repeat.Edits);
        Assert.Equal("assets.noIndex", Assert.Single(repeat.Findings).Code);
    }

    [Fact]
    public async Task InterruptedApplicationDoesNotDuplicateTheExtractedStyleOrOverwriteAnExistingFile()
    {
        _app.Write(Styles, "custom");
        var first = await Plan();
        Assert.Equal("assets.generatedConfig", first.Findings[0].Code);
        Assert.Equal("App/wwwroot/custom-css/styles-1.css", Assert.Single(first.Findings[1].Evidence).Path);
        UpgradeWorkspace.ApplyDirect([.. first.Edits.OfType<WorkspaceEdit.WriteFile>()]);

        var resumed = await Plan();

        Assert.Equal(MigrationStatus.Completed, resumed.Status);
        Assert.Empty(resumed.Edits.OfType<WorkspaceEdit.WriteFile>());
        var remaining = Assert.Single(resumed.Edits.OfType<WorkspaceEdit.DeleteFile>());
        Assert.Equal(Path.GetFullPath(Path.Join(_app.Root, "App", Index)), remaining.Path);
        Assert.Equal("custom", _app.Read(Styles));
        Assert.Contains(".custom", _app.Read("wwwroot/custom-css/styles-1.css"), StringComparison.Ordinal);
        Assert.Contains("https://example.org/app.css", _app.Read(Config), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AConcurrentConfigCreationBlocksTheWholeBatch()
    {
        var plan = await Plan();
        Assert.Equal(MigrationStatus.Completed, plan.Status);
        Assert.Equal(3, plan.Edits.Count(edit => edit is WorkspaceEdit.WriteFile or WorkspaceEdit.DeleteFile));
        _app.Write(Config, "local changes");
        Assert.Throws<IOException>(() => UpgradeWorkspace.ApplyDirect(plan.Edits));

        Assert.Equal(Markup, _app.Read(Index));
        Assert.Equal("local changes", _app.Read(Config));
        Assert.False(File.Exists(Path.Join(_app.Root, "App", Styles)));
    }

    [Fact]
    public async Task BlockedIndexDeletionDoesNotCreateAssets()
    {
        var plan = await Plan();
        _app.Write(Index, "new markup");
        Assert.Throws<IOException>(() => UpgradeWorkspace.ApplyDirect(plan.Edits));

        Assert.Equal("new markup", _app.Read(Index));
        Assert.False(File.Exists(Path.Join(_app.Root, "App", Config)));
        Assert.False(File.Exists(Path.Join(_app.Root, "App", Styles)));
    }
}
