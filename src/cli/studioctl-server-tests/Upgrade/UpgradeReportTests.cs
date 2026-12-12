using Altinn.Studio.Cli.Upgrade;
using Studioctl.Tests.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade;

public sealed class UpgradeReportTests
{
    [Fact]
    public async Task SubscribersReceiveTheRecordedDecisionBeforeTheNextRuleRuns()
    {
        var events = new List<UpgradeProgress>();
        var report = new UpgradeReport { Trace = new UpgradeTrace(events.Add) };
        using var app = new TempAppFolder();
        var pipeline = app.Pipeline(report, TestContext.Current.CancellationToken);
        var site = new UpgradeEvidence("App/Program.cs", 3, "Method");
        var evidence = new List<UpgradeEvidence> { site };
        var review = UpgradeFinding.Manual("test.review", evidence: evidence);
        var first = Migration.Define(
            "first",
            _ => MigrationResult.Grouped([new UpgradePart("files", [review]), new UpgradePart("bindings", [])], [])
        );
        UpgradeProgress[] beforeSecond = [];
        var second = Migration.Define(
            "second",
            _ =>
            {
                evidence.Clear();
                beforeSecond = [.. events];
                return new MigrationResult([UpgradeFinding.Skip("test.current")]);
            }
        );

        await pipeline.Run([first, second]);

        Assert.Equal(MigrationStatus.Manual, pipeline.Status);
        Assert.Equal(["first", "second"], report.Steps.Select(step => step.RuleId));
        Assert.Equal(
            [UpgradeActivityState.Started, UpgradeActivityState.Manual, UpgradeActivityState.Started],
            beforeSecond.Select(e => e.State)
        );
        Assert.Same(report.Steps[0], beforeSecond[1].Step);
        Assert.All(events.Where(e => e.State == UpgradeActivityState.Started), e => Assert.Null(e.Step));
        var step = report.Steps[0];
        var action = Assert.Single(step.Findings);
        Assert.Equal(site, Assert.Single(action.Evidence));
        Assert.Equal("first", action.RuleId);
        Assert.Equal("files", action.PartId);
        Assert.Same(action, Assert.Single(step.Parts[0].Findings));
        Assert.True(step.Parts[1].IsUnchanged);
        Assert.Same(report.Steps[1], events[^1].Step);
        Assert.Equal(UpgradeActivityState.Skipped, events[^1].State);
        Assert.Equal("test.current", Assert.Single(report.Steps[1].Findings).Code);
    }

    [Fact]
    public void AResultMustBelongToTheActiveRule()
    {
        var events = new List<UpgradeProgress>();
        var trace = new UpgradeTrace(events.Add);
        var step = new UpgradeStep("unrelated", new MigrationResult());
        using (
            var activity = trace.Start(
                UpgradePhase.Plan,
                UpgradeOperation.RunRule,
                TestContext.Current.CancellationToken,
                "expected"
            )
        )
            Assert.Throws<InvalidOperationException>(() => activity.End(step: step));

        Assert.Equal(UpgradeActivityState.Failed, events[^1].State);
        Assert.All(events, e => Assert.Null(e.Step));
    }

    [Fact]
    public void FailureAdviceStaysWithTheFailedPart()
    {
        var failure = UpgradeFinding.Failed("migration.failed", new FileFailure("file missing", false));
        var advice = UpgradeFinding.Manual("layouts.keptOnFailure");
        var result = MigrationResult
            .Grouped([new("before", []), new("during", [failure])], [])
            .WithFailureAction(advice);
        var step = new UpgradeStep("layouts.documents", result);

        Assert.Equal(MigrationStatus.Failed, step.Status);
        Assert.True(step.Parts[0].IsUnchanged);
        Assert.Equal([failure.Code, advice.Code], step.Parts[1].Findings.Select(f => f.Code));
        Assert.All(step.Findings, f => Assert.Equal("during", f.PartId));
        Assert.Same(step.Parts[1].Findings[1], step.Findings[1]);
    }
}
