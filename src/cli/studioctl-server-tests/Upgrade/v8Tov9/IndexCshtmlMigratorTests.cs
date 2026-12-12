using System.Text;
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
        Assert.Contains(finding.Evidence, e => e.Path == "App/" + Index);
        Assert.Contains(finding.Evidence, e => e.Path == "App/" + Config);
        Assert.Equal(existing, _app.Read(Config));
        Assert.Equal(Markup, _app.Read(Index));
        Assert.False(Directory.Exists(Path.Join(_app.Root, "App", "wwwroot")));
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

        Assert.Equal(existing, _app.ReadBytes(Config));
        Assert.Contains(".custom", _app.Read(Styles), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Join(_app.Root, "App", Index)));
        Assert.Empty((await Plan()).Edits);
    }

    [Fact]
    public async Task InterruptedApplicationDoesNotDuplicateTheExtractedStyleOrOverwriteAnExistingFile()
    {
        _app.Write(Styles, "custom");
        var first = await Plan();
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
