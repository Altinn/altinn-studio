using System.Text;
using System.Text.Json;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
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
        Assert.Contains($"but framework {missing} ", Assert.Single(plan.Messages).Text, StringComparison.Ordinal);
        var pair = Assert.Single(plan.Findings).RequireDetail<IndexIssue.IncompleteTemplate>();
        Assert.Equal(missing == "CSS", (pair.Present & FrameworkAssets.Scripts) != 0);
        Assert.Equal(missing == "JS", (pair.Present & FrameworkAssets.Stylesheets) != 0);
        await AssertSameBlockedCause(plan);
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
        var deletion = Assert.Single(plan.Edits);
        Assert.Equal(Path.GetFullPath(Path.Join(_app.Root, "App", Index)), deletion.Path);
        Assert.Null(deletion.Proposed);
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
        Assert.Contains("unexpected elements", Assert.Single(plan.Messages).Text, StringComparison.Ordinal);
        var unexpected = Assert.Single(plan.Findings).RequireDetail<IndexIssue.UnexpectedMarkup>();
        Assert.Equal(IndexRegion.Head, Assert.Single(unexpected.Elements).Region);
        await AssertSameBlockedCause(plan);
    }

    [Fact]
    public async Task InvalidUtf8RetainsTheIndexAndTheSourceReason()
    {
        _app.WriteBytes(Index, [0xff, 0x01]);

        var plan = await Plan();

        Assert.IsType<IndexIssue.InvalidEncoding>(Assert.Single(plan.Findings).Detail);
        Assert.Contains("UTF-8", Assert.Single(plan.Todos), StringComparison.Ordinal);
        await AssertSameBlockedCause(plan);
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

        var action = Assert.Single(plan.Findings);
        var razor = action.RequireDetail<IndexIssue.Razor>();
        Assert.Equal(
            [RazorKind.ControlFlow, RazorKind.Expression, RazorKind.CodeBlock],
            razor.Directives.Select(directive => directive.Kind)
        );
        Assert.Equal([2, 1, 3], action.Evidence.Select(site => site.Line));
        var message = Assert.Single(plan.Todos);
        Assert.Contains("\n- @if at:", message, StringComparison.Ordinal);
        Assert.Contains("\n- @Html. at:", message, StringComparison.Ordinal);
        Assert.Contains("\n- @{ (code block) at:", message, StringComparison.Ordinal);
        Assert.Contains("private-value", message, StringComparison.Ordinal);
        Assert.DoesNotContain("private-value", JsonSerializer.Serialize(action), StringComparison.Ordinal);
        await AssertSameBlockedCause(plan);
    }

    private async Task AssertSameBlockedCause(MigrationResult plan)
    {
        var planned = Assert.Single(plan.Findings);
        var action = Assert.Single(
            await IndexCshtmlMigrator.InspectSource(_app.Files, TestContext.Current.CancellationToken)
        );

        Assert.Equal(MigrationStatus.Manual, plan.Status);
        Assert.Empty(plan.Edits);
        Assert.True(action.RequiresManualWork);
        Assert.Equal(UpgradeDisposition.Blocked, action.Disposition);
        Assert.Equal(planned.Code, action.Code);
        Assert.Equal(planned.ActionId, action.ActionId);
        Assert.Equal(planned.Evidence, action.Evidence);
        Assert.Equal(planned.Detail, action.Detail);
        Assert.NotNull(action.Detail);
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
        var scripts = result.Findings[1].RequireDetail<ExtractedAssets>();
        Assert.Equal(
            [
                InlineClassification.UnknownWindowAssignments,
                InlineClassification.MissingAppIdentity,
                InlineClassification.UnparsedScript,
            ],
            scripts.Files.Select(script => script.Classification)
        );
        Assert.Equal(
            scripts.Files.Select(script => script.Path),
            result.Findings[1].Evidence.Select(site => site.Path)
        );
        Assert.Equal("Extracted 3 inline JS block(s) to /App/wwwroot/custom-js/", result.Messages[1].Text);
        DocumentEdit.ApplyAll(result.Edits);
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
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicationRetiresOnlyTheEmptyParentsOfTheDeletedIndex(bool hasSibling)
    {
        var views = Path.Join(_app.Root, "App/views");
        if (hasSibling)
            Directory.CreateDirectory(Path.Join(views, "Shared"));
        var token = TestContext.Current.CancellationToken;
        using var workspace = UpgradeWorkspace.Create(_app.Root, token);
        var pipeline = new MigrationPipeline(workspace.Root, workspace.Journal, new UpgradeReport(), token);
        var rule = Migration.Define(
            "index",
            "Index",
            "No changes",
            async context => await new IndexCshtmlMigrator(context.Root).Plan(context.CancellationToken)
        );

        Assert.Equal(MigrationStatus.Completed, await pipeline.Run(rule));
        Assert.True(File.Exists(Path.Join(_app.Root, "App", Index)));
        workspace.Apply(workspace.InspectCandidate(token), token);

        Assert.False(Directory.Exists(Path.Join(views, "Home")));
        Assert.Equal(hasSibling, Directory.Exists(views));
        Assert.Equal(hasSibling, Directory.Exists(Path.Join(views, "Shared")));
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
        Assert.Equal("v9.assets.conflict", finding.Code);
        Assert.Equal("reconcileAssets", finding.ActionId);
        Assert.True(finding.RequiresManualWork);
        await AssertSameBlockedCause(result);
        Assert.Contains(finding.Evidence, e => e.Path == "App/" + Index);
        Assert.Contains(finding.Evidence, e => e.Path == "App/" + Config);
        Assert.Equal(existing, _app.Read(Config));
        Assert.Equal(Markup, _app.Read(Index));
        Assert.False(Directory.Exists(Path.Join(_app.Root, "App", "wwwroot")));
    }

    [Fact]
    public async Task AssetConflictsDistinguishDirectoriesAndDifferentOrUnreadableFiles()
    {
        var path = _app.Write(Config, "{}");
        Assert.Equal(AssetsConflictKind.DifferentContent, await Cause());
        _app.Write(Config, "broken");
        Assert.Equal(AssetsConflictKind.InvalidJson, await Cause());
        _app.WriteBytes(Config, [0xff, 0x01]);
        Assert.Equal(AssetsConflictKind.InvalidEncoding, await Cause());
        File.Delete(path);
        Directory.CreateDirectory(path);
        Assert.Equal(AssetsConflictKind.Directory, await Cause());

        async Task<AssetsConflictKind> Cause()
        {
            var result = await Plan();
            await AssertSameBlockedCause(result);
            return Assert.Single(result.Findings).RequireDetail<AssetsConflict>().Kind;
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
        DocumentEdit.ApplyAll(plan.Edits);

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
        Assert.Equal(new ExternalAssets(1, 0), first.Findings[0].RequireDetail<ExternalAssets>());
        Assert.Equal("App/wwwroot/custom-css/styles-1.css", Assert.Single(first.Findings[1].Evidence).Path);
        DocumentEdit.ApplyAll([.. first.Edits.Where(edit => edit.Proposed is not null)]);

        var resumed = await Plan();

        Assert.Equal(MigrationStatus.Completed, resumed.Status);
        var remaining = Assert.Single(resumed.Edits);
        Assert.Equal(Path.GetFullPath(Path.Join(_app.Root, "App", Index)), remaining.Path);
        Assert.Null(remaining.Proposed);
        Assert.Equal("custom", _app.Read(Styles));
        Assert.Contains(".custom", _app.Read("wwwroot/custom-css/styles-1.css"), StringComparison.Ordinal);
        Assert.Contains("https://example.org/app.css", _app.Read(Config), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AConcurrentConfigCreationBlocksTheWholeBatch()
    {
        var plan = await Plan();
        Assert.Equal(MigrationStatus.Completed, plan.Status);
        Assert.Equal(3, plan.Edits.Count);
        _app.Write(Config, "local changes");
        Assert.Throws<IOException>(() => DocumentEdit.ApplyAll(plan.Edits));

        Assert.Equal(Markup, _app.Read(Index));
        Assert.Equal("local changes", _app.Read(Config));
        Assert.False(File.Exists(Path.Join(_app.Root, "App", Styles)));
    }

    [Fact]
    public async Task BlockedIndexDeletionDoesNotCreateAssets()
    {
        var plan = await Plan();
        _app.Write(Index, "new markup");
        Assert.Throws<IOException>(() => DocumentEdit.ApplyAll(plan.Edits));

        Assert.Equal("new markup", _app.Read(Index));
        Assert.False(File.Exists(Path.Join(_app.Root, "App", Config)));
        Assert.False(File.Exists(Path.Join(_app.Root, "App", Styles)));
    }
}
