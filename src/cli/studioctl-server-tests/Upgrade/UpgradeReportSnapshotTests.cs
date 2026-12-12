using System.Text.Json;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.StudioctlServer.Studioctl;
using Studioctl.Tests.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade;

public sealed class UpgradeReportSnapshotTests
{
    [Fact]
    public void GroupedDiagnosticsDoNotExposeTheTemporaryWorkspace()
    {
        using var app = new TempAppFolder();
        app.Write("ui/task/layouts/Broken.json", "{");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        var report = new UpgradeReport();
        var file = Path.Join(workspace.Root, "App/ui/task/layouts/Broken.json");
        var failure = UpgradeFinding.Failed("migration.failed", new FileFailure($"{file} could not be read", false));
        var parts = new List<UpgradePart> { new("layouts.pages", [failure]) };
        report.Record("layouts.documents", MigrationResult.Grouped(parts, []));
        using var plan = new UpgradePlan(UpgradeOutcome.Failed, report, "", "", workspace);
        parts.Clear();
        report.Record("later", new MigrationResult());

        var snapshot = Assert.Single(plan.Assessment.Steps);
        var part = Assert.Single(snapshot.Parts);
        Assert.Same(Assert.Single(plan.Assessment.Findings), Assert.Single(part.Findings));
        var message = Assert.Single(UpgradePresentation.RenderPart(part, plan.Paths).Messages);
        Assert.Equal($"{Path.Join(app.Root, "App/ui/task/layouts/Broken.json")} could not be read", message.Text);
        Assert.DoesNotContain(
            workspace.Root,
            JsonSerializer.Serialize(plan.Assessment.Findings),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void AFailureDoesNotHideEarlierManualWorkOrCopyLocalDiagnostics()
    {
        var report = new UpgradeReport();
        var failure = UpgradeFinding.Failed("migration.failed", new FileFailure("private input", false));
        var decisions = new MigrationResult([
            UpgradeFinding.Manual("test.first"),
            UpgradeFinding.Checked("test.checked"),
            UpgradeFinding.Manual("test.second"),
            failure,
        ]);
        report.Record("layout.files", decisions);

        using var plan = new UpgradePlan(UpgradeOutcome.Failed, report, "", "");

        Assert.Equal(
            ["test.first", "test.second"],
            plan.Assessment.Findings.Where(f => f.RequiresManualWork).Select(f => f.Code)
        );
        Assert.Equal("migration.failed", Assert.Single(plan.Assessment.Findings, f => f.IsFailure).Code);
        Assert.All(plan.Assessment.Findings, f => Assert.Equal("layout.files", f.RuleId));
        Assert.DoesNotContain(
            "private input",
            JsonSerializer.Serialize(plan.Assessment.Findings),
            StringComparison.Ordinal
        );
    }
}
