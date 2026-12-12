using Altinn.Studio.StudioctlServer.Upgrades.Tests.v8Tov9;

namespace Altinn.Studio.StudioctlServer.Upgrades.Tests;

public sealed class UpgradeReportSnapshotTests
{
    [Fact]
    public void GroupedDiagnosticsDoNotExposeTheTemporaryWorkspace()
    {
        using var app = new TempAppFolder();
        app.Write("ui/task/layouts/Broken.json", "{");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        var report = new UpgradeReport();
        var step = report.BeginStep("Layouts", "layout.files");
        var file = Path.Join(workspace.Root, "App/ui/task/layouts/Broken.json");
        step.Add($"{file} could not be read", UpgradeMessageStatus.Todo);
        step.Parts = [new UpgradeStep("Layout files", step.Messages)];

        using var plan = new UpgradePlan(UpgradeOutcome.Manual, report, "", "", workspace);
        step.Ok("added after planning");

        var snapshot = Assert.Single(plan.Steps);
        var message = Assert.Single(Assert.Single(snapshot.Parts).Messages);
        Assert.Equal(Assert.Single(snapshot.Messages), message);
        Assert.Equal($"{Path.Join(app.Root, "App/ui/task/layouts/Broken.json")} could not be read", message.Text);
    }

    [Fact]
    public void AFailureDoesNotHideEarlierManualWorkOrCopyLocalDiagnostics()
    {
        var report = new UpgradeReport();
        var step = report.BeginStep("Layouts", "layout.files");
        step.Add("private input", UpgradeMessageStatus.Todo);
        step.Ok("intermediate result");
        step.Add("second issue", UpgradeMessageStatus.Todo);
        step.Add("tool output", UpgradeMessageStatus.Failed);

        using var plan = new UpgradePlan(UpgradeOutcome.Failed, report, "", "");

        Assert.Equal([0, 2, 3], plan.Findings.Select(f => f.MessageIndex));
        Assert.Equal(
            [UpgradeSeverity.Manual, UpgradeSeverity.Manual, UpgradeSeverity.Error],
            plan.Findings.Select(f => f.Severity)
        );
        Assert.All(
            plan.Findings,
            f =>
            {
                Assert.Equal("layout.files", f.RuleId);
                Assert.Null(f.Title);
                Assert.Null(f.Guidance);
            }
        );
    }
}
