using System.Text;
using Altinn.Studio.Cli.Upgrade;
using Studioctl.Tests.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade;

public sealed class MigrationPipelineTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProposalsStayPrivateUntilTheEntireRuleHasSucceeded(bool fail)
    {
        using var app = new TempAppFolder();
        app.Write("value", "input");
        var token = TestContext.Current.CancellationToken;
        using var workspace = UpgradeWorkspace.Create(app.Root, token);
        var file = Path.Combine(workspace.Root, "App", "value");
        var pipeline = new MigrationPipeline(UpgradeApp.From(workspace), workspace, new UpgradeReport(), token);
        string? observed = null;
        var rule = Migration.Define(
            "batch",
            "Batch",
            _ =>
            {
                var edit = WorkspaceEdit.Replace(file, File.ReadAllBytes(file), "candidate"u8.ToArray());
                observed = File.ReadAllText(file);
                if (fail)
                    throw new InvalidDataException("A later transformation was unsafe");
                return new MigrationResult(edits: [edit]);
            }
        );

        await pipeline.Run(rule);

        Assert.Equal("input", observed);
        Assert.Equal(fail ? MigrationStatus.Failed : MigrationStatus.Completed, pipeline.Status);
        Assert.Equal(fail ? "input" : "candidate", await File.ReadAllTextAsync(file, token));
        Assert.Equal("input", app.Read("value"));
    }

    [Fact]
    public async Task ToolsCanObserveIntermediateRevisionsInThePrivateWorkspace()
    {
        using var app = new TempAppFolder();
        var token = TestContext.Current.CancellationToken;
        using var workspace = UpgradeWorkspace.Create(app.Root, token);
        var pipeline = new MigrationPipeline(UpgradeApp.From(workspace), workspace, new UpgradeReport(), token);
        var path = Path.Join(workspace.Root, "value");
        var rule = Migration.Define(
            "restore",
            "Restore",
            async context =>
            {
                context.Flush([WorkspaceEdit.CreateText(path, "first")]);
                var input = await File.ReadAllTextAsync(path, context.CancellationToken);
                context.Flush([
                    WorkspaceEdit.Replace(path, "first"u8.ToArray(), Encoding.UTF8.GetBytes(input + " second")),
                ]);
                return new MigrationResult();
            }
        ) with
        {
            AllowsIntermediateWrites = true,
        };

        await pipeline.Run(rule);

        Assert.Equal(MigrationStatus.Completed, pipeline.Status);
        Assert.Equal("first second", await File.ReadAllTextAsync(path, token));
        Assert.Equal(["restore"], Assert.Single(workspace.InspectCandidate(token).Changes).Owners);
        Assert.False(File.Exists(Path.Join(app.Root, "value")));
    }

    [Fact]
    public async Task RulesConsumeThePreviousRevisionAndRetainManualFindingsAcrossCleanSteps()
    {
        using var app = new TempAppFolder();
        app.Write("value", "1");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        var path = Path.Join(workspace.Root, "App", "value");
        var report = new UpgradeReport();
        var pipeline = new MigrationPipeline(UpgradeApp.From(workspace), workspace, report, CancellationToken.None);
        var manual = UpgradeFinding.Manual("settings.chooseValue", "Choose a value");

        Migration Increment(string id, bool requiresReview) =>
            Migration.Define(
                id,
                id,
                _ =>
                {
                    var bytes = File.ReadAllBytes(path);
                    return new MigrationResult(
                        edits: [WorkspaceEdit.Replace(path, bytes, [(byte)(bytes[0] + 1)])],
                        findings: requiresReview ? [manual] : []
                    );
                }
            );

        await pipeline.Run([Increment("one", true), Increment("two", false)]);

        Assert.Equal(MigrationStatus.Manual, pipeline.Status);
        Assert.Equal(manual with { RuleId = "one" }, Assert.Single(report.Findings));
        Assert.Equal(["one", "two"], report.Steps.Select(s => s.RuleId));
        Assert.Equal(["one", "two"], Assert.Single(workspace.InspectCandidate(CancellationToken.None).Changes).Owners);
        Assert.Equal("3", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal("1", app.Read("value"));
    }

    [Fact]
    public async Task AManualDecisionCanRetainInputsWithoutWithholdingIndependentEdits()
    {
        using var app = new TempAppFolder();
        app.Write("old", "input");
        var token = TestContext.Current.CancellationToken;
        using var workspace = UpgradeWorkspace.Create(app.Root, token);
        var report = new UpgradeReport();
        var pipeline = new MigrationPipeline(UpgradeApp.From(workspace), workspace, report, token);
        var convert = Migration.Define(
            "convert",
            "Convert",
            _ => new MigrationResult([UpgradeFinding.Manual("test.chooseBinding", "Choose binding")])
        );
        var cleanup = Migration
            .Define(
                "cleanup",
                "Cleanup",
                context =>
                {
                    var path = Path.Join(context.Root, "App", "old");
                    return new MigrationResult(edits: [WorkspaceEdit.Delete(path, File.ReadAllBytes(path))]);
                }
            )
            .Requires(convert);
        var independent = Migration.Define(
            "independent",
            "Independent",
            context => new MigrationResult(edits: [WorkspaceEdit.Create(Path.Join(context.Root, "new"), [1])])
        );

        await pipeline.Run([convert, cleanup, independent]);

        Assert.Equal(MigrationStatus.Manual, pipeline.Status);
        Assert.True(report.CanApply);
        var blocked = Assert.Single(report.Events, o => o.State == UpgradeProgressState.Blocked);
        Assert.Equal("cleanup", blocked.Id);
        Assert.NotNull(blocked.BlockedBy);
        Assert.Equal(["convert"], blocked.BlockedBy);
        Assert.Equal("new", Assert.Single(workspace.InspectCandidate(token).Changes).Path);
    }

    [Fact]
    public async Task AnUnexpectedFailureStopsEvenIndependentRulesAndLaterBatches()
    {
        var report = new UpgradeReport();
        using var app = new TempAppFolder();
        var pipeline = app.Pipeline(report, TestContext.Current.CancellationToken);
        var broken = Migration.Define("parse", "Parse", MigrationResult (_) => throw new IOException("unreadable"));
        var convert = Migration.Define("convert", "Convert", _ => new MigrationResult());
        var cleanup = Migration.Define("cleanup", "Cleanup", _ => new MigrationResult()).Requires(convert);

        await pipeline.Run([broken, convert]);
        await pipeline.Run(cleanup);

        Assert.Equal(MigrationStatus.Failed, pipeline.Status);
        using var plan = new UpgradePlan(UpgradeOutcome.Failed, report, "", "");
        Assert.Equal(["parse", "convert", "cleanup"], plan.Events.Select(o => o.Id));
        Assert.Equal(
            [UpgradeProgressState.Failed, UpgradeProgressState.Skipped, UpgradeProgressState.Skipped],
            plan.Events.Select(o => o.State)
        );
        Assert.Equal("migration.failed", Assert.Single(plan.Findings).Code);
    }

    [Fact]
    public async Task UnavailableInputBlocksOnlyConsumersAndCarriesTheCauseThroughReadOnlyChecks()
    {
        var report = new UpgradeReport();
        using var app = new TempAppFolder();
        var pipeline = app.Pipeline(report, TestContext.Current.CancellationToken);
        var target = Migration.Define(
            "target",
            "Target",
            _ => MigrationResult.Unavailable(UpgradeFinding.Failed("test.noPackages", "No packages available"))
        );
        var restore = Migration.Define("restore", "Restore", _ => new MigrationResult()).Requires(target);
        var finding = UpgradeFinding.Manual("metadata.binding", "Fix binding");
        var convert = Migration.Define("convert", "Convert", _ => new MigrationResult()).Requires(restore) with
        {
            AnalyzeIfBlocked = (_, _) => Task.FromResult<IReadOnlyList<UpgradeFinding>>([finding]),
        };
        var cleanup = Migration.Define("cleanup", "Cleanup", _ => new MigrationResult()).Requires(convert);
        var independent = Migration.Define("inspect", "Inspect", _ => new MigrationResult());

        await pipeline.Run([target, restore, convert, cleanup, independent]);

        Assert.Equal(MigrationStatus.Unavailable, pipeline.Status);
        Assert.False(report.CanApply);
        Assert.Equal(["target", "convert", "inspect"], report.Steps.Select(step => step.RuleId));
        Assert.Equal(["test.noPackages", finding.Code], report.Findings.Select(f => f.Code));
        var blocked = report.Events.Where(o => o.State == UpgradeProgressState.Blocked).ToArray();
        Assert.Equal(["restore", "convert", "cleanup"], blocked.Select(o => o.Id));
        Assert.All(
            blocked,
            o =>
            {
                Assert.NotNull(o.BlockedBy);
                Assert.Equal(["target"], o.BlockedBy);
            }
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecoveryRequiresAnIntactJournalAndNoPartialWrites(bool intact)
    {
        using var app = new TempAppFolder();
        var token = TestContext.Current.CancellationToken;
        using var workspace = UpgradeWorkspace.Create(app.Root, token);
        var report = new UpgradeReport();
        var pipeline = new MigrationPipeline(UpgradeApp.From(workspace), workspace, report, token);
        var failed = Migration.Define(
            "resolve",
            "Resolve",
            context =>
            {
                if (!intact)
                    File.WriteAllText(Path.Join(context.Root, "output"), "undeclared");
                return MigrationResult.Unavailable(UpgradeFinding.Failed("test.noPackages", "No packages"));
            }
        );
        var inspect = Migration.Define("inspect", "Inspect", _ => new MigrationResult());

        await pipeline.Run([failed, inspect]);

        Assert.Equal(intact ? MigrationStatus.Unavailable : MigrationStatus.Failed, pipeline.Status);
        var inspectEvent = Assert.Single(report.Events, o => o.Id == "inspect");
        Assert.Equal(UpgradeProgressState.Skipped, inspectEvent.State);
        Assert.Equal(intact, inspectEvent.Step is not null);
    }

    [Fact]
    public async Task CancellationAfterPlanningDiscardsReturnedEdits()
    {
        using var app = new TempAppFolder();
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        var pipeline = new MigrationPipeline(
            UpgradeApp.From(workspace),
            workspace,
            new UpgradeReport(),
            cancellation.Token
        );
        var migration = Migration.Define(
            "create",
            "Create",
            context =>
            {
                cancellation.Cancel();
                return new MigrationResult(edits: [WorkspaceEdit.Create(Path.Join(context.Root, "new"), [1])]);
            }
        );

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pipeline.Run(migration));
        Assert.Empty(workspace.InspectCandidate(CancellationToken.None).Changes);
    }

    [Fact]
    public async Task RejectsForwardReferencesAndDuplicateRuleIds()
    {
        using var app = new TempAppFolder();
        var pipeline = app.Pipeline(new UpgradeReport(), TestContext.Current.CancellationToken);
        var first = Migration.Define("first", "First", _ => new MigrationResult());
        var last = Migration.Define("last", "Last", _ => new MigrationResult());
        var second = Migration.Define("second", "Second", _ => new MigrationResult()).Requires(last);

        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.Run([first, second, last]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.Run([first, first]));
    }
}
