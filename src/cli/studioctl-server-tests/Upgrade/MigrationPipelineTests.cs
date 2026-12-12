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
        var report = new UpgradeReport();
        var pipeline = new MigrationPipeline(workspace.Root, workspace.Journal, report, token);
        string? observed = null;
        var rule = Migration.Define(
            "batch",
            "Batch",
            "Unchanged",
            context =>
            {
                context.Edits.Write(file, "candidate");
                observed = File.ReadAllText(file);
                if (fail)
                    throw new InvalidDataException("A later transformation was unsafe");
                return new MigrationResult();
            }
        );

        await pipeline.Run(rule);

        Assert.Equal("input", observed);
        Assert.Equal(fail ? MigrationStatus.Failed : MigrationStatus.Completed, pipeline.Status);
        Assert.Equal(fail ? "input" : "candidate", await File.ReadAllTextAsync(file, token));
        Assert.Equal("input", app.Read("value"));
    }

    [Fact]
    public async Task SourceChecksCannotReturnEdits()
    {
        using var app = new TempAppFolder();
        var token = TestContext.Current.CancellationToken;
        var pipeline = new MigrationPipeline(app.Root, null, new UpgradeReport(), token);
        var path = Path.Combine(app.Root, "must-not-exist");
        var rule = Migration.CheckSource(
            "source",
            "Source",
            "No changes",
            _ => ValueTask.FromResult(new MigrationResult(edits: [new DocumentEdit(path, null, [1])]))
        );
        Assert.Equal(MigrationStatus.Failed, await pipeline.Run(rule));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task RulesConsumeThePreviousRevisionAndRetainManualFindingsAcrossCleanSteps()
    {
        using var app = new TempAppFolder();
        app.Write("value", "1");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        var path = Path.Join(workspace.Root, "App", "value");
        var trace = new List<string>();
        var report = new UpgradeReport { Trace = new UpgradeTrace(e => trace.Add($"{e.RuleId}-{e.State}")) };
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
            Migration.Define(
                id,
                "Increment",
                "Unchanged",
                _ =>
                {
                    trace.Add(id);
                    var bytes = File.ReadAllBytes(path);
                    return new MigrationResult(
                        edits: [new DocumentEdit(path, bytes, [(byte)(bytes[0] + 1)])],
                        findings: requiresReview ? [manual] : []
                    );
                }
            );

        await pipeline.Run([Increment("one", true), Increment("two", false)]);

        Assert.Equal(["one-Started", "one", "one-Manual", "two-Started", "two", "two-Completed"], trace);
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
        var pipeline = new MigrationPipeline(workspace.Root, workspace.Journal, report, token);
        var convert = Migration.Define(
            "convert",
            "Convert",
            "Unchanged",
            _ => new MigrationResult([new("Choose a binding", UpgradeMessageStatus.Todo)])
        );
        var cleanup = Migration
            .Define(
                "cleanup",
                "Retire",
                "Unchanged",
                context =>
                {
                    context.Edits.Delete(Path.Join(context.Root, "App", "old"));
                    return new MigrationResult();
                }
            )
            .Requires(convert);
        var independent = Migration.Define(
            "independent",
            "Independent",
            "Unchanged",
            context => new MigrationResult(edits: [new DocumentEdit(Path.Join(context.Root, "new"), null, [1])])
        );

        await pipeline.Run([convert, cleanup, independent]);

        Assert.Equal(MigrationStatus.Manual, pipeline.Status);
        Assert.True(report.CanApply);
        var check = Assert.Single(report.BlockedChecks);
        Assert.Equal("rules", check.Name);
        Assert.Equal(["convert"], check.BlockedBy);
        Assert.Equal(["cleanup"], check.BlockedRules);
        Assert.Equal("new", Assert.Single(workspace.InspectCandidate(token).Changes).Path);
    }

    [Fact]
    public async Task AGroupPrerequisiteCannotReplaceTheRulesOwnDependencies()
    {
        var events = new List<UpgradeProgress>();
        var report = new UpgradeReport { Trace = new UpgradeTrace(events.Add) };
        var pipeline = new MigrationPipeline(".", null, report, TestContext.Current.CancellationToken);
        static Migration Manual(string id) =>
            Migration.Define(id, id, "Unchanged", _ => new MigrationResult([new("Review", UpgradeMessageStatus.Todo)]));
        static Migration MustNotRun(string id) =>
            Migration.Define(id, id, "Unchanged", MigrationResult (_) => throw new InvalidOperationException(id));
        var source = Manual("source");
        var package = Manual("package");
        var model = MustNotRun("model").Requires(source);
        var checks = 0;
        var edit = MustNotRun("edit").Requires(model).Requires(package).Requires(source).Requires(null) with
        {
            RequiredForApplication = true,
            AnalyzeIfBlocked = (_, _) =>
            {
                checks++;
                return Task.FromResult<IReadOnlyList<UpgradeFinding>>([]);
            },
        };
        var verify = MustNotRun("verify").Requires(edit);
        await pipeline.Run([source, package, model, edit, verify]);

        Assert.Equal(MigrationStatus.Manual, pipeline.Status);
        Assert.False(report.CanApply);
        Assert.Equal(1, checks);
        var examined = events.Where(e => e.RuleId == "edit").ToList();
        Assert.Equal([UpgradeActivityState.Started, UpgradeActivityState.Blocked], examined.Select(e => e.State));
        Assert.Equal(["source", "package"], examined[1].BlockedBy);
        var unexamined = Assert.Single(events, e => e.RuleId == "verify");
        Assert.Equal(UpgradeActivityState.Blocked, unexamined.State);
        Assert.Equal(examined[1].BlockedBy, unexamined.BlockedBy);
        Assert.Equal(["source", "package"], pipeline.Check("verify", verify).BlockedBy);
        Assert.Equal(["source", "package", "edit"], report.Steps.Select(s => s.RuleId));
        Assert.Collection(
            report.BlockedChecks,
            sourceCheck =>
            {
                Assert.Equal("migration", sourceCheck.Name);
                Assert.Equal(["model", "edit", "verify"], sourceCheck.BlockedRules);
            },
            packageCheck =>
            {
                Assert.Equal("migration", packageCheck.Name);
                Assert.Equal(["edit", "verify"], packageCheck.BlockedRules);
            }
        );
    }

    [Fact]
    public async Task AnUnexpectedFailureStopsEvenIndependentRules()
    {
        var events = new List<UpgradeProgress>();
        var report = new UpgradeReport { Trace = new UpgradeTrace(events.Add) };
        var pipeline = new MigrationPipeline(".", null, report, CancellationToken.None);
        var convert = Migration.Define(
            "convert",
            "Convert",
            "Unchanged",
            MigrationResult (_) => throw new IOException("unreadable file")
        );
        var cleanup = Migration.Define("cleanup", "Delete inputs", "Unchanged", _ => new MigrationResult());

        await pipeline.Run([convert, cleanup]);

        Assert.Equal(MigrationStatus.Failed, pipeline.Status);
        Assert.Equal(
            [UpgradeActivityState.Started, UpgradeActivityState.Failed, UpgradeActivityState.NotRun],
            events.Select(e => e.State)
        );
        Assert.Equal("cleanup", events[^1].RuleId);
        var failure = Assert.Single(Assert.Single(report.Steps).Messages);
        Assert.Equal(UpgradeMessageStatus.Failed, failure.Status);
        Assert.Contains("unreadable file", failure.Text);
    }

    [Fact]
    public async Task UnavailableInputBlocksOnlyConsumersAndCarriesTheCauseThroughReadOnlyChecks()
    {
        var events = new List<UpgradeProgress>();
        var report = new UpgradeReport { Trace = new UpgradeTrace(events.Add) };
        var pipeline = new MigrationPipeline(".", null, report, TestContext.Current.CancellationToken);
        var target = Migration.Define(
            "target",
            "Select target",
            "Unchanged",
            _ => MigrationResult.Unavailable("No packages")
        );
        var restore = Migration.Define("restore", "Restore", "Unchanged", _ => new MigrationResult()).Requires(target);
        var finding = UpgradeFinding.Decision(
            "binding",
            "metadata",
            "fix",
            UpgradeSeverity.Manual,
            UpgradeDisposition.Manual,
            []
        );
        var convert = Migration
            .Define("convert", "Convert", "Unchanged", _ => new MigrationResult())
            .Requires(restore) with
        {
            AnalyzeIfBlocked = (_, _) => Task.FromResult<IReadOnlyList<UpgradeFinding>>([finding]),
        };
        var cleanup = Migration.Define("cleanup", "Cleanup", "Unchanged", _ => new MigrationResult()).Requires(convert);
        var independent = Migration.Define("inspect", "Inspect", "Unchanged", _ => new MigrationResult());

        await pipeline.Run([target, restore, convert, cleanup, independent]);

        Assert.Equal(MigrationStatus.Unavailable, pipeline.Status);
        Assert.False(report.CanApply);
        Assert.Equal(["target", "convert", "inspect"], report.Steps.Select(step => step.RuleId));
        Assert.Equal(
            [
                UpgradeActivityState.Unavailable,
                UpgradeActivityState.Blocked,
                UpgradeActivityState.Blocked,
                UpgradeActivityState.Blocked,
                UpgradeActivityState.Skipped,
            ],
            events.Where(e => e.State != UpgradeActivityState.Started).Select(e => e.State)
        );
        Assert.True(report.Steps[1].Structured);
        Assert.Empty(report.Steps[1].Messages);
        Assert.Equal(finding with { RuleId = "convert" }, Assert.Single(report.Findings));
        var blocked = Assert.Single(report.BlockedChecks);
        Assert.Equal(["target"], blocked.BlockedBy);
        Assert.Equal(["restore", "convert", "cleanup"], blocked.BlockedRules);
        Assert.Equal("blocked", pipeline.Check("convert", convert).Status);
        Assert.Equal("passed", pipeline.Check("inspect", independent).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecoveryRequiresAnIntactJournalAndNoPartialWrites(bool declared)
    {
        using var app = new TempAppFolder();
        var token = TestContext.Current.CancellationToken;
        using var workspace = UpgradeWorkspace.Create(app.Root, token);
        var report = new UpgradeReport();
        var pipeline = new MigrationPipeline(workspace.Root, workspace.Journal, report, token);
        var failed = Migration.Define(
            "resolve",
            "Resolve",
            "Unchanged",
            context =>
            {
                var path = Path.Join(context.Root, "output");
                if (declared)
                    context.Edits.Write(path, "partial");
                else
                    File.WriteAllText(path, "undeclared");
                return MigrationResult.Unavailable("No packages");
            }
        );
        var inspect = Migration.Define("inspect", "Inspect", "Unchanged", _ => new MigrationResult());

        await pipeline.Run([failed, inspect]);

        if (declared)
        {
            Assert.False(File.Exists(Path.Join(workspace.Root, "output")));
            Assert.Equal(MigrationStatus.Unavailable, pipeline.Status);
            Assert.Equal("passed", pipeline.Check("inspect", inspect).Status);
        }
        else
        {
            var message = Assert.Single(Assert.Single(report.Steps).Messages);
            Assert.Equal(UpgradeMessageStatus.Failed, message.Status);
            Assert.Contains("undeclared write", message.Text, StringComparison.Ordinal);
            Assert.Equal("not run", pipeline.Check("inspect", inspect).Status);
        }
    }

    [Fact]
    public async Task ABlockedCheckCannotClaimVerifiedEdits()
    {
        using var app = new TempAppFolder();
        var token = TestContext.Current.CancellationToken;
        using var workspace = UpgradeWorkspace.Create(app.Root, token);
        var report = new UpgradeReport();
        var pipeline = new MigrationPipeline(workspace.Root, workspace.Journal, report, token);
        var prerequisite = Migration.Define(
            "resolve",
            "Resolve",
            "Unchanged",
            _ => new MigrationResult([new("Choose a target", UpgradeMessageStatus.Todo)])
        );
        var claimed = UpgradeFinding.Decision(
            "binding",
            "metadata",
            "fix",
            UpgradeSeverity.Info,
            UpgradeDisposition.Verified,
            []
        );
        var rule = Migration.Define("rule", "Rule", "Unchanged", _ => new MigrationResult()).Requires(prerequisite) with
        {
            AnalyzeIfBlocked = (_, _) => Task.FromResult<IReadOnlyList<UpgradeFinding>>([claimed]),
        };

        await pipeline.Run([prerequisite, rule]);

        Assert.Equal(MigrationStatus.Failed, pipeline.Status);
        Assert.Empty(workspace.InspectCandidate(token).Changes);
        var failure = Assert.Single(report.Steps[1].Messages);
        Assert.Equal(UpgradeMessageStatus.Failed, failure.Status);
        Assert.Contains("read-only check", failure.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task VerificationFailureAfterAnUnavailableInputStillStopsTheRun()
    {
        var report = new UpgradeReport();
        var pipeline = new MigrationPipeline(".", null, report, TestContext.Current.CancellationToken);
        var unavailable = Migration.Define("lookup", "Resolve", "Clean", _ => MigrationResult.Unavailable("Offline"));
        var failed = Migration.Define(
            "verify",
            "Verify",
            "Clean",
            _ => new MigrationResult(
                findings:
                [
                    UpgradeFinding.Decision(
                        "invalid",
                        "metadata",
                        "check",
                        UpgradeSeverity.Error,
                        UpgradeDisposition.Failed,
                        []
                    ),
                ]
            )
        );
        var skipped = Migration.Define("next", "Next", "Clean", _ => new MigrationResult());

        await pipeline.Run([unavailable, failed, skipped]);

        Assert.Equal(MigrationStatus.Failed, pipeline.Status);
        Assert.Equal(["lookup", "verify"], report.Steps.Select(s => s.RuleId));
        Assert.Equal("not run", pipeline.Check("next", skipped).Status);
        Assert.Equal("invalid", Assert.Single(report.Findings).Code);
    }

    [Fact]
    public void ResultsRetainTheirDecisionAndRejectConflictingBatches()
    {
        var messages = new List<UpgradeMessage> { new("Review", UpgradeMessageStatus.Todo) };
        var edits = new List<DocumentEdit> { new("file", null, [1]) };
        var result = new MigrationResult(messages, edits: edits);
        messages.Clear();
        edits.Clear();

        Assert.Equal(MigrationStatus.Manual, result.Status);
        Assert.Equal("Review", Assert.Single(result.Messages).Text);
        Assert.Equal("file", Assert.Single(result.Edits).Path);
        Assert.Throws<InvalidOperationException>(() => result.WithEdits(result.Edits));
        Assert.Throws<InvalidOperationException>(() => MigrationResult.Unavailable("Offline").WithEdits(result.Edits));
        Assert.Throws<InvalidOperationException>(() =>
            new MigrationResult([new("Failed", UpgradeMessageStatus.Failed)], edits: result.Edits)
        );
    }

    [Fact]
    public async Task AForwardReferenceIsRejectedBeforeTheFirstRuleRuns()
    {
        var report = new UpgradeReport();
        var pipeline = new MigrationPipeline(".", null, report, TestContext.Current.CancellationToken);
        var first = Migration.Define("first", "First", "Unchanged", _ => new MigrationResult());
        var last = Migration.Define("last", "Last", "Unchanged", _ => new MigrationResult());
        var second = Migration
            .Define("second", "Second", "Unchanged", _ => new MigrationResult())
            .Requires(last)
            .Requires(first);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.Run([first, second, last]));

        Assert.Contains("requires 'last'", error.Message, StringComparison.Ordinal);
        Assert.Empty(report.Steps);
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
        var migration = Migration.Define(
            "create",
            "Create",
            "Unchanged",
            context =>
            {
                cancellation.Cancel();
                return new MigrationResult(edits: [new DocumentEdit(Path.Join(context.Root, "new"), null, [1])]);
            }
        );

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pipeline.Run(migration));
        Assert.Empty(workspace.InspectCandidate(CancellationToken.None).Changes);
    }

    [Fact]
    public async Task TheSameRuleCannotBeRegisteredTwice()
    {
        var pipeline = new MigrationPipeline(".", null, new UpgradeReport(), CancellationToken.None);
        var migration = Migration.Define("same", "Step", "Unchanged", _ => new MigrationResult());
        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.Run([migration, migration]));
    }
}
