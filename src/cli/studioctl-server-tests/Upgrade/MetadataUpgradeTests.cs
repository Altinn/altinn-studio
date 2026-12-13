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
        var summary = Assert.IsType<UpgradeSummary>(applied.Summary);
        var finding = Assert.Single(summary.Findings, f => f.Code == "metadata.convertTaskId");
        Assert.Equal("app.dataTypeTaskIds", finding.RuleId);
        Assert.Equal(UpgradeFindingKind.Changed, finding.Kind);

        var location = Assert.Single(finding.Evidence);
        Assert.Equal(AppPaths.Metadata, location.Path);
        Assert.Equal("model", location.Symbol);

        var receipt = Assert.Single(summary.Changes, c => c.Path == AppPaths.Metadata);
        Assert.True(receipt.Applied && receipt.Staged);
        Assert.Contains("app.dataTypeTaskIds", receipt.Proposal.Owners);
        Assert.Equal("""{/* c */"dataTypes":[{"id":"model","taskIds":["Task_1"]}]}""", app.Read(file));
        Assert.DoesNotContain(summary.Findings, f => f.RuleId == "app.dataTypeTaskIds" && f.RequiresManualWork);
    }
}
