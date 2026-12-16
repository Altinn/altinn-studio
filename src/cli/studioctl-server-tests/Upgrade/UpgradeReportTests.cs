using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.StudioctlServer.Studioctl;
using Studioctl.Tests.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade;

public sealed class UpgradeReportTests
{
    [Fact]
    public async Task SubscribersReceiveTheRecordedDecisionBeforeTheNextRuleRuns()
    {
        var events = new List<UpgradeProgress>();
        var report = new UpgradeReport(events.Add);
        using var app = new TempAppFolder();
        var pipeline = app.Pipeline(report, TestContext.Current.CancellationToken);
        var site = new UpgradeEvidence("App/Program.cs", 3, "Method");
        var review = UpgradeFinding.Manual("test.review", "Review Method", [site]);
        var first = Migration.Define("first", "First", _ => new MigrationResult([review]));
        UpgradeProgress[] beforeSecond = [];
        var second = Migration.Define(
            "second",
            "Second",
            _ =>
            {
                beforeSecond = [.. events];
                return new MigrationResult([UpgradeFinding.Skip("test.current", "Already current")]);
            }
        );

        await pipeline.Run([first, second]);

        Assert.Equal(MigrationStatus.Manual, pipeline.Status);
        Assert.Equal(["first", "second"], report.Steps.Select(step => step.RuleId));
        Assert.Equal(
            [UpgradeProgressState.Started, UpgradeProgressState.Manual, UpgradeProgressState.Started],
            beforeSecond.Select(e => e.State)
        );
        Assert.Equal("first", Assert.Single(report.Steps[0].Findings).RuleId);
        Assert.Equal(UpgradeProgressState.Skipped, events[^1].State);
    }

    [Fact]
    public void PlanSnapshotsTranslateWorkspacePathsAndRetainManualWorkOnFailure()
    {
        using var app = new TempAppFolder();
        app.Write("ui/task/layouts/Broken.json", "{");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        var report = new UpgradeReport();
        var file = Path.Join(workspace.Root, "App/ui/task/layouts/Broken.json");
        var result = new MigrationResult([
            UpgradeFinding.Manual("test.first", "First manual step"),
            UpgradeFinding.Failed("migration.failed", $"{file} could not be read"),
        ]).WithFailureAction(UpgradeFinding.Manual("layouts.keptOnFailure", "Fix the broken file and rerun."));
        report.Record("layouts.documents", result, "Layout files");

        using var plan = new UpgradePlan(UpgradeOutcome.Failed, report, "", "", workspace);
        report.Record("later", new MigrationResult(), "Later");

        var snapshot = Assert.Single(plan.Steps);
        Assert.Equal(["test.first", "migration.failed", "layouts.keptOnFailure"], plan.Findings.Select(f => f.Code));
        Assert.All(plan.Findings, f => Assert.Equal("layouts.documents", f.RuleId));
        var messages = OldResponses.ToStepResponse(snapshot, plan.Paths).Messages;
        Assert.Contains(
            messages,
            m => m.Text == $"{Path.Join(app.Root, "App/ui/task/layouts/Broken.json")} could not be read"
        );
    }
}
