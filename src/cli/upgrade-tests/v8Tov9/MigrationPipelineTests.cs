using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class MigrationPipelineTests
{
    [Fact]
    public async Task RulesConsumeThePreviousRevisionAndRetainManualFindingsAcrossCleanSteps()
    {
        using var app = new TempAppFolder();
        app.Write("value", "1");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        var path = Path.Join(workspace.Root, "App", "value");
        var trace = new List<string>();
        var report = new UpgradeReport { StepStarted = (name, _) => trace.Add(name) };
        var pipeline = new MigrationPipeline(workspace.Root, workspace.Journal, report, CancellationToken.None);
        var manual = new UpgradeFinding(
            "v9.check",
            "Settings",
            "check",
            "",
            UpgradeSeverity.Manual,
            "Choose a value",
            "",
            []
        );

        Migration Increment(string id, bool requiresReview) =>
            Migration.Sync(
                id,
                "Increment",
                "Unchanged",
                _ =>
                {
                    trace.Add(id);
                    var bytes = File.ReadAllBytes(path);
                    return new MigrationResult
                    {
                        Edits = [new DocumentEdit(path, bytes, [(byte)(bytes[0] + 1)])],
                        Findings = requiresReview ? [manual] : [],
                    };
                }
            );

        await pipeline.Run([Increment("one", true), Increment("two", false)]);

        Assert.Equal(["Increment", "one", "Increment", "two"], trace);
        Assert.Equal(MigrationStatus.Manual, pipeline.Status);
        Assert.Equal(manual with { RuleId = "one" }, Assert.Single(report.Findings));
        Assert.Equal(["one", "two"], report.Steps.Select(s => s.RuleId));
        Assert.Equal(["one", "two"], Assert.Single(workspace.InspectCandidate(CancellationToken.None).Changes).Owners);
        Assert.Equal("3", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal("1", app.Read("value"));
    }

    [Fact]
    public async Task AFailedRulePreventsDependentCleanup()
    {
        var report = new UpgradeReport();
        var pipeline = new MigrationPipeline(".", null, report, CancellationToken.None);
        var convert = Migration.Sync("convert", "Convert", "Unchanged", _ => throw new IOException("unreadable file"));
        var cleanup = Migration.Sync("cleanup", "Delete inputs", "Unchanged", _ => new MigrationResult());

        await pipeline.Run([convert, cleanup]);

        Assert.Equal(MigrationStatus.Failed, pipeline.Status);
        var failure = Assert.Single(Assert.Single(report.Steps).Messages);
        Assert.Equal(UpgradeMessageStatus.Failed, failure.Status);
        Assert.Contains("unreadable file", failure.Text);
    }

    [Fact]
    public async Task CancellationAfterPlanningDiscardsReturnedEdits()
    {
        using var app = new TempAppFolder();
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        var pipeline = new MigrationPipeline(
            workspace.Root,
            workspace.Journal,
            new UpgradeReport(),
            cancellation.Token
        );
        var migration = Migration.Sync(
            "create",
            "Create",
            "Unchanged",
            context =>
            {
                cancellation.Cancel();
                return new MigrationResult { Edits = [new DocumentEdit(Path.Join(context.Root, "new"), null, [1])] };
            }
        );

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pipeline.Run(migration));
        Assert.Empty(workspace.InspectCandidate(CancellationToken.None).Changes);
    }

    [Fact]
    public async Task TheSameRuleCannotBeRegisteredTwice()
    {
        var pipeline = new MigrationPipeline(".", null, new UpgradeReport(), CancellationToken.None);
        var migration = Migration.Sync("same", "Step", "Unchanged", _ => new MigrationResult());
        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.Run([migration, migration]));
    }
}
