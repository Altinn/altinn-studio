using System.Text.Json;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.Frontend3To4;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class Frontend3To4UpgradeTests
{
    private const string Page = "App/ui/layouts/Page.json";
    private const string Text = "App/config/texts/resource.nb.json";

    private static TestApp Source() =>
        TestApp
            .Empty()
            .WithFile(AppPaths.Index, """<script src="/altinn-app-frontend/3/altinn-app-frontend.js"></script>""")
            .WithFile(Text, """{"resources":[]}""")
            .WithFile(
                AppPaths.Metadata,
                """{"dataTypes":[{"id":"model","taskId":"Task_1","appLogic":{"classRef":"Example.Model"}}]}"""
            )
            .WithFile(Page, """{"data":{"layout":[]}}""");

    private static Task<UpgradePlan> Plan(AppFolder app) =>
        new UpgradeEngine().Plan(
            new UpgradeRequest(app.Root, new Frontend3To4Upgrade()),
            token: TestContext.Current.CancellationToken
        );

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ApplyingRetiresOnlyEmptiedFoldersAndRepeatingNeedsNoChanges(bool newChild)
    {
        using var app = new AppFolder(Source().WithFile("App/ui/layouts/assets/notes.txt", "keep"));
        var layouts = app.PathOf("App/ui/layouts");
        var unrelated = Directory.CreateDirectory(app.PathOf("other"));
        var plan = await Plan(app);
        Assert.Equal(UpgradeOutcome.Completed, plan.Outcome);
        Assert.True(File.Exists(app.PathOf(Page)));
        Assert.Contains(
            plan.Changes,
            c => c.Path.Value == "App/ui/form/layouts/Page.json" && c.Operation == FileOperation.Create
        );
        if (newChild)
            Directory.CreateDirectory(Path.Join(layouts, "local"));
        plan.Apply(token: TestContext.Current.CancellationToken);
        Assert.True(File.Exists(app.PathOf("App/ui/form/layouts/Page.json")));
        Assert.Equal("keep", app.Text("App/ui/form/layouts/assets/notes.txt"));
        Assert.False(File.Exists(app.PathOf(Page)));
        Assert.False(Directory.Exists(Path.Join(layouts, "assets")));
        Assert.True(Directory.Exists(unrelated.FullName));
        Assert.Equal(newChild, Directory.Exists(Path.Join(layouts, "local")));
        Assert.Equal(newChild, Directory.Exists(layouts));
        var repeat = await Plan(app);
        Assert.Equal(UpgradeOutcome.Completed, repeat.Outcome);
        Assert.Empty(repeat.Changes);
        Assert.DoesNotContain(repeat.Steps.SelectMany(s => s.Findings), f => f.Kind == FindingKind.Warning);
    }

    [Fact]
    public async Task FormAndReceiptUseSeparateFoldersAndFrontend4Schemas()
    {
        using var app = new AppFolder(
            Source()
                .WithFile(
                    AppPaths.Index,
                    "<link href='altinn-app-frontend.css'>\n<script src='altinn-app-frontend.js'></script>"
                )
                .WithFile(AppPaths.UiSettings, """{"receiptLayoutName":"Done","pages":{"order":["Page"]}}""")
                .WithFile("App/ui/layouts/Done.json", """{"data":{"layout":[]}}""")
                .WithFile(Text, """{"resources":[{"variables":[{"dataSource":"dataModel.default"}]}]}""")
        );
        var plan = await Plan(app);
        Assert.Equal(UpgradeOutcome.Completed, plan.Outcome);
        Assert.Contains(plan.Steps.SelectMany(s => s.Findings), f => f.Code == "texts.defaultModel");
        plan.Apply(token: TestContext.Current.CancellationToken);
        Assert.Equal(4, AppFrontendVersionReader.Read(app.Text(AppPaths.Index))?.Major);
        Assert.Contains("/4/altinn-app-frontend.css", app.Text(AppPaths.Index));
        Assert.DoesNotContain("receiptLayoutName", app.Text("App/ui/form/Settings.json"));
        Assert.False(File.Exists(app.PathOf("App/ui/form/layouts/Done.json")));
        using var receipt = JsonDocument.Parse(app.Text("App/ui/receipt/Settings.json"));
        Assert.Equal("Done", receipt.RootElement.GetProperty("pages").GetProperty("order")[0].GetString());
        foreach (
            var path in new[]
            {
                AppPaths.Metadata,
                AppPaths.LayoutSets,
                AppPaths.Footer,
                Text,
                "App/ui/form/Settings.json",
                "App/ui/form/layouts/Page.json",
                "App/ui/receipt/Settings.json",
                "App/ui/receipt/layouts/Done.json",
            }
        )
        {
            using var file = JsonDocument.Parse(app.Text(path));
            Assert.StartsWith(
                "https://altinncdn.no/toolkits/altinn-app-frontend/4/schemas/json/",
                file.RootElement.GetProperty("$schema").GetString()
            );
        }
        Assert.Empty((await Plan(app)).Changes);
    }

    [Theory]
    [InlineData(AppPaths.Metadata)]
    [InlineData(AppPaths.Index)]
    [InlineData(Text)]
    [InlineData(Page)]
    public async Task IncompleteCheckoutExposesNoCandidate(string missing)
    {
        using var app = new AppFolder(Source().WithoutFile(missing).WithFile(AppPaths.Project, "<Project />"));
        var plan = await Plan(app);
        Assert.Equal(UpgradeOutcome.Failed, plan.Outcome);
        Assert.False(plan.CanApply);
        Assert.Empty(plan.Changes);
        Assert.Equal("<Project />", app.Text(AppPaths.Project));
        Assert.DoesNotContain(
            plan.Steps.SelectMany(s => s.Findings),
            f => f.Message.Contains(app.Root, StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task AnIndexThatDoesNotLoadFrontend4FailsVerification()
    {
        using var app = new AppFolder(Source().WithFile(AppPaths.Index, "<html></html>"));
        var plan = await Plan(app);
        Assert.Equal("frontend.version", plan.Problem?.Code);
        Assert.False(plan.CanApply);
    }

    [Fact]
    public async Task AnOrphanedLayoutSetFailsVerification()
    {
        using var app = new AppFolder(Source().WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"orphan"}]}"""));
        var plan = await Plan(app);
        Assert.Equal("layouts.missingFolders", plan.Problem?.Code);
        Assert.False(plan.CanApply);
    }
}
