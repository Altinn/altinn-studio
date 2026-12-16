using System.Text.Json;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.Frontend3To4;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class FormLayoutSetTests
{
    private const string Model = """{"id":"model","taskId":"Task_1","appLogic":{"classRef":"Example.Model"}}""";

    private static TestApp App(string types) =>
        TestApp
            .Empty()
            .WithFile(AppPaths.Metadata, $$"""{"dataTypes":[{{types}}]}""")
            .WithFile("App/ui/FormLayout.json", "page");

    [Fact]
    public async Task BindsFirstModelAndMovesSinglePageAndCompanionFiles()
    {
        var app = App("null,{\"appLogic\":false},{\"id\":\"attachment\"}," + Model + "," + Model)
            .WithFile(AppPaths.UiSettings, "settings")
            .WithFile("App/ui/RuleHandler.js", "handler")
            .WithFile("App/ui/RuleConfiguration.json", "config")
            .WithFile("App/ui/keep.txt", "stay");
        var run = await UpgradeRun.Of(app, new FormLayoutSet());
        Assert.Equal("page", run.Text("App/ui/form/layouts/FormLayout.json"));
        Assert.Equal("settings", run.Text("App/ui/form/Settings.json"));
        Assert.Equal("config", run.Text("App/ui/form/RuleConfiguration.json"));
        Assert.Equal("handler", run.Text("App/ui/form/RuleHandler.js"));
        Assert.Equal("stay", run.Text("App/ui/keep.txt"));
        Assert.Equal(2, run.Findings.Count(f => f.Code == "layouts.invalidModel"));
        using var mapping = JsonDocument.Parse(run.Text(AppPaths.LayoutSets));
        var set = Assert.Single(mapping.RootElement.GetProperty("sets").EnumerateArray());
        Assert.Equal("form", set.GetProperty("id").GetString());
        Assert.Equal("model", set.GetProperty("dataType").GetString());
        Assert.Equal("Task_1", set.GetProperty("tasks")[0].GetString());
    }

    [Fact]
    public async Task LayoutDirectoryTakesPrecedenceOverSinglePage()
    {
        var run = await UpgradeRun.Of(App(Model).WithFile("App/ui/layouts/one.json", "p"), new FormLayoutSet());
        Assert.Equal("page", run.Text("App/ui/FormLayout.json"));
        Assert.Equal("p", run.Text("App/ui/form/layouts/one.json"));
    }

    [Theory]
    [InlineData("""{"appLogic":{"classRef":"x"}}""")]
    [InlineData("""{"appLogic":{"classRef":"x"},"id":7,"taskId":"task"}""")]
    [InlineData("""{"appLogic":{"classRef":"x"},"id":"a","taskId":true}""")]
    [InlineData("""{"appLogic":{"classRef":"x"},"id":"a"}""")]
    public async Task CannotSubstituteALaterModelForTheFirst(string first)
    {
        var run = await UpgradeRun.Of(App(first + "," + Model), new FormLayoutSet());
        Assert.Equal(["layouts.invalidModel", "layouts.noModel"], run.Findings.Select(f => f.Code));
        Assert.Empty(Assert.Single(run.Steps).ChangedFiles);
    }

    [Fact]
    public async Task MissingModelWarnsThenReceiptFails()
    {
        var run = await UpgradeRun.Of(App("{}"), new FormLayoutSet(), new CustomReceipt());
        Assert.Contains(run.Findings, f => f.Code == "layouts.noModel");
        Assert.Equal(StepStatus.Failed, run.Step("layouts.customReceipt").Status);
        Assert.Equal("page", run.Text("App/ui/FormLayout.json"));
    }

    [Theory]
    [InlineData("App/ui/form/layouts/other.json")]
    [InlineData("App/ui/form/Settings.json")]
    [InlineData("App/ui/form/RuleHandler.js")]
    [InlineData("App/ui/form/RuleConfiguration.json")]
    public async Task OccupiedDestinationStopsTheEntireMove(string existing)
    {
        var app = App(Model)
            .WithFile("App/ui/layouts/p.json", "page")
            .WithFile(AppPaths.UiSettings, "s")
            .WithFile("App/ui/RuleHandler.js", "h")
            .WithFile("App/ui/RuleConfiguration.json", "c")
            .WithFile(existing, "keep");
        var run = await UpgradeRun.Of(app, new FormLayoutSet());
        Assert.Equal("layouts.occupied", Assert.Single(run.Findings).Code);
        Assert.Empty(Assert.Single(run.Steps).ChangedFiles);
    }

    [Fact]
    public async Task AnExistingMappingNeedsNoMetadataOrMoves()
    {
        var run = await UpgradeRun.Of(
            TestApp.Empty().WithFile(AppPaths.LayoutSets, "{}").WithFile("App/ui/layouts/p.json", "p"),
            new FormLayoutSet()
        );
        Assert.Empty(run.Findings);
        Assert.Equal("p", run.Text("App/ui/layouts/p.json"));
    }

    [Theory]
    [InlineData("App/ui/FormLayout.json", "checkout.missingUi")]
    [InlineData(AppPaths.Metadata, "checkout.missingMetadata")]
    public async Task RequiredInputs(string absent, string code)
    {
        var run = await UpgradeRun.Of(App(Model).WithoutFile(absent), new FormLayoutSet());
        Assert.Equal(code, Assert.Single(run.Findings).Code);
    }
}
