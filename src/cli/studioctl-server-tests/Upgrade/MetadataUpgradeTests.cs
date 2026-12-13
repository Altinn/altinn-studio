using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.StudioctlServer.Studioctl;
using Studioctl.Tests.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade;

public sealed class MetadataUpgradeTests
{
    [Fact]
    public async Task ApplyRetainsTheAnalyzerLocationAndPreservesTheCommentAndBinding()
    {
        using var app = new TempAppFolder();
        app.WriteSourceApp();
        const string file = "config/applicationmetadata.json";
        var source = TaskBindingApps.Commented.ReadText(AppPaths.Metadata);
        app.Write(file, source);
        app.CommitEverything();
        var request = new AppUpgradeRequest("v9", app.Root, null, false, false);
        using var service = new AppUpgradeService();
        var token = TestContext.Current.CancellationToken;
        var applied = await service.RunAsync(request, token);
        var finding = Assert.Single(applied.Findings, f => f.Code == "metadata.convertTaskId");
        Assert.Equal("app.dataTypeTaskIds", finding.RuleId);
        Assert.Equal(UpgradeFindingKind.Changed, finding.Kind);

        var location = Assert.Single(finding.Evidence);
        Assert.Equal(AppPaths.Metadata, location.Path);
        Assert.Equal("model", location.Symbol);

        var change = Assert.Single(applied.RecordedChanges, c => c.Path == AppPaths.Metadata);
        var stagedPaths = Assert.IsAssignableFrom<IReadOnlySet<string>>(applied.StagedPaths);
        Assert.Contains(AppPaths.Metadata, stagedPaths);
        Assert.Contains("app.dataTypeTaskIds", change.Owners);
        Assert.Equal("""{/* c */"dataTypes":[{"id":"model","taskIds":["Task_1"]}]}""", app.Read(file));
        Assert.DoesNotContain(applied.Findings, f => f.RuleId == "app.dataTypeTaskIds" && f.RequiresManualWork);
    }
}
