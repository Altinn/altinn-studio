using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.StudioctlServer.Studioctl;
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
        var pipeline = new MigrationPipeline(workspace.Journal, report, token);
        string? observed = null;
        var rule = Migration.Define(
            "batch",
            context =>
            {
                var edit = new DocumentEdit(file, File.ReadAllBytes(file), "candidate"u8.ToArray());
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
    public async Task SourceChecksCannotReturnEdits()
    {
        using var app = new TempAppFolder();
        var token = TestContext.Current.CancellationToken;
        var pipeline = app.Pipeline(new UpgradeReport(), token);
        var path = Path.Combine(app.Root, "must-not-exist");
        var rule = Migration.CheckSource(
            "source",
            _ => new MigrationResult(edits: [new DocumentEdit(path, null, [1])])
        );
        await pipeline.Run(rule);
        Assert.Equal(MigrationStatus.Failed, pipeline.Status);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task SourceChecksCannotRetireAnEmptyFolder()
    {
        using var app = new TempAppFolder();
        var folder = Directory.CreateDirectory(Path.Join(app.Root, "keep")).FullName;
        var pipeline = app.Pipeline(new UpgradeReport(), TestContext.Current.CancellationToken);
        await pipeline.Run(Migration.CheckSource("source", _ => new MigrationResult(retirements: [new(folder)])));
        Assert.Equal(MigrationStatus.Failed, pipeline.Status);
        Assert.True(Directory.Exists(folder));
    }

    [Fact]
    public async Task ToolsCanObserveIntermediateRevisionsInThePrivateWorkspace()
    {
        using var app = new TempAppFolder();
        var token = TestContext.Current.CancellationToken;
        using var workspace = UpgradeWorkspace.Create(app.Root, token);
        var pipeline = new MigrationPipeline(workspace.Journal, new UpgradeReport(), token);
        var path = Path.Join(workspace.Root, "value");
        var rule = Migration.RunTool(
            "restore",
            async (context, writer) =>
            {
                writer.Write(path, "first");
                var input = await File.ReadAllTextAsync(path, context.CancellationToken);
                writer.Write(path, input + " second");
                return new MigrationResult();
            }
        );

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
        var trace = new List<string>();
        var report = new UpgradeReport { Trace = new UpgradeTrace(e => trace.Add($"{e.RuleId}-{e.State}")) };
        var pipeline = new MigrationPipeline(workspace.Journal, report, CancellationToken.None);
        var manual = UpgradeFinding.Manual("settings.chooseValue");

        Migration Increment(string id, bool requiresReview) =>
            Migration.Define(
                id,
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
        var pipeline = new MigrationPipeline(workspace.Journal, report, token);
        var convert = Migration.Define(
            "convert",
            _ => new MigrationResult([UpgradeFinding.Manual("test.chooseBinding")])
        );
        var cleanup = Migration
            .Define(
                "cleanup",
                context =>
                {
                    var path = Path.Join(context.Root, "App", "old");
                    return new MigrationResult(edits: [new DocumentEdit(path, File.ReadAllBytes(path), null)]);
                }
            )
            .Requires(convert);
        var independent = Migration.Define(
            "independent",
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
        using var app = new TempAppFolder();
        var pipeline = app.Pipeline(report, TestContext.Current.CancellationToken);
        static Migration Manual(string id) =>
            Migration.Define(id, _ => new MigrationResult([UpgradeFinding.Manual("test.review")]));
        static Migration MustNotRun(string id) =>
            Migration.Define(id, MigrationResult (_) => throw new InvalidOperationException(id));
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
        var assessment = new UpgradeAssessment(UpgradeOutcome.Manual, report);
        Assert.Equal(["source", "package", "model", "edit", "verify"], assessment.Operations.Select(o => o.RuleId));
        Assert.Same(examined[1], assessment.Operations[3]);
        Assert.Same(assessment.Steps[2], assessment.Operations[3].Step);
        Assert.Same(unexamined, assessment.Operations[4]);
        Assert.Null(assessment.Operations[4].Step);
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
    public async Task APlanKeepsUnexaminedRulesAcrossBatchesWithoutASubscriber()
    {
        var report = new UpgradeReport();
        using var app = new TempAppFolder();
        var pipeline = app.Pipeline(report, TestContext.Current.CancellationToken);
        var broken = Migration.Define("parse", MigrationResult (_) => throw new IOException("unreadable"));
        var convert = Migration.Define("convert", _ => new MigrationResult());
        var cleanup = Migration.Define("cleanup", _ => new MigrationResult()).Requires(convert);

        await pipeline.Run([broken, convert]);
        await pipeline.Run(cleanup);
        var assessment = new UpgradeAssessment(UpgradeOutcome.Failed, report);
        Assert.Equal(["parse", "convert", "cleanup"], assessment.Operations.Select(o => o.RuleId));
        Assert.Equal(
            [UpgradeActivityState.Failed, UpgradeActivityState.NotRun, UpgradeActivityState.NotRun],
            assessment.Operations.Select(o => o.State)
        );
        Assert.Same(Assert.Single(assessment.Steps), assessment.Operations[0].Step);
        Assert.All(assessment.Operations.Skip(1), operation => Assert.Null(operation.Step));
        Assert.Equal("migration.failed", Assert.Single(assessment.Findings).Code);
        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.Run(convert));
    }

    [Fact]
    public async Task AnUnexpectedFailureStopsEvenIndependentRules()
    {
        var events = new List<UpgradeProgress>();
        var report = new UpgradeReport { Trace = new UpgradeTrace(events.Add) };
        using var app = new TempAppFolder();
        var pipeline = app.Pipeline(report, CancellationToken.None);
        var convert = Migration.Define("convert", MigrationResult (_) => throw new IOException("unreadable file"));
        var cleanup = Migration.Define("cleanup", _ => new MigrationResult());

        await pipeline.Run([convert, cleanup]);

        Assert.Equal(MigrationStatus.Failed, pipeline.Status);
        Assert.Equal(
            [UpgradeActivityState.Started, UpgradeActivityState.Failed, UpgradeActivityState.NotRun],
            events.Select(e => e.State)
        );
        Assert.Equal("cleanup", events[^1].RuleId);
        var failure = Assert.Single(Assert.Single(report.RenderedSteps).Messages);
        Assert.Equal(UpgradeMessageStatus.Failed, failure.Status);
        Assert.Contains("unreadable file", failure.Text);
    }

    [Fact]
    public async Task UnavailableInputBlocksOnlyConsumersAndCarriesTheCauseThroughReadOnlyChecks()
    {
        var events = new List<UpgradeProgress>();
        var report = new UpgradeReport { Trace = new UpgradeTrace(events.Add) };
        using var app = new TempAppFolder();
        var pipeline = app.Pipeline(report, TestContext.Current.CancellationToken);
        var target = Migration.Define(
            "target",
            _ => MigrationResult.Unavailable(UpgradeFinding.Failed("test.noPackages"))
        );
        var restore = Migration.Define("restore", _ => new MigrationResult()).Requires(target);
        var finding = UpgradeFinding.Decision(
            "binding",
            "metadata",
            "fix",
            UpgradeSeverity.Manual,
            UpgradeDisposition.Manual,
            []
        );
        var convert = Migration.Define("convert", _ => new MigrationResult()).Requires(restore) with
        {
            AnalyzeIfBlocked = (_, _) => Task.FromResult<IReadOnlyList<UpgradeFinding>>([finding]),
        };
        var cleanup = Migration.Define("cleanup", _ => new MigrationResult()).Requires(convert);
        var independent = Migration.Define("inspect", _ => new MigrationResult());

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
        Assert.Equal(finding with { RuleId = "convert" }, Assert.Single(report.Steps[1].Findings));
        Assert.Equal(["test.noPackages", finding.Code], report.Findings.Select(f => f.Code));
        var blocked = Assert.Single(report.BlockedChecks);
        Assert.Equal(["target"], blocked.BlockedBy);
        Assert.Equal(["restore", "convert", "cleanup"], blocked.BlockedRules);
        Assert.Equal(UpgradeCheckStatus.Unavailable, pipeline.Check("target", target).Status);
        Assert.Equal(UpgradeCheckStatus.Blocked, pipeline.Check("convert", convert).Status);
        Assert.Equal(UpgradeCheckStatus.Passed, pipeline.Check("inspect", independent).Status);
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
        var pipeline = new MigrationPipeline(workspace.Journal, report, token);
        var failed = Migration.Define(
            "resolve",
            context =>
            {
                var path = Path.Join(context.Root, "output");
                if (!intact)
                    File.WriteAllText(path, "undeclared");
                return MigrationResult.Unavailable(UpgradeFinding.Failed("test.noPackages"));
            }
        );
        var inspect = Migration.Define("inspect", _ => new MigrationResult());

        await pipeline.Run([failed, inspect]);

        if (intact)
        {
            Assert.False(File.Exists(Path.Join(workspace.Root, "output")));
            Assert.Equal(MigrationStatus.Unavailable, pipeline.Status);
            Assert.Equal(UpgradeCheckStatus.Passed, pipeline.Check("inspect", inspect).Status);
        }
        else
        {
            var message = Assert.Single(Assert.Single(report.RenderedSteps).Messages);
            Assert.Equal(UpgradeMessageStatus.Failed, message.Status);
            Assert.Contains("undeclared write", message.Text, StringComparison.Ordinal);
            Assert.Equal(UpgradeCheckStatus.NotRun, pipeline.Check("inspect", inspect).Status);
        }
    }

    [Fact]
    public async Task ABlockedCheckCannotClaimVerifiedEdits()
    {
        using var app = new TempAppFolder();
        var token = TestContext.Current.CancellationToken;
        using var workspace = UpgradeWorkspace.Create(app.Root, token);
        var report = new UpgradeReport();
        var pipeline = new MigrationPipeline(workspace.Journal, report, token);
        var prerequisite = Migration.Define(
            "resolve",
            _ => new MigrationResult([UpgradeFinding.Manual("test.chooseTarget")])
        );
        var claimed = UpgradeFinding.Decision(
            "binding",
            "metadata",
            "fix",
            UpgradeSeverity.Info,
            UpgradeDisposition.Verified,
            []
        );
        var rule = Migration.Define("rule", _ => new MigrationResult()).Requires(prerequisite) with
        {
            AnalyzeIfBlocked = (_, _) => Task.FromResult<IReadOnlyList<UpgradeFinding>>([claimed]),
        };

        await pipeline.Run([prerequisite, rule]);

        Assert.Equal(MigrationStatus.Failed, pipeline.Status);
        Assert.Empty(workspace.InspectCandidate(token).Changes);
        var failure = Assert.Single(report.RenderedSteps[1].Messages);
        Assert.Equal(UpgradeMessageStatus.Failed, failure.Status);
        Assert.Contains("read-only check", failure.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task VerificationFailureAfterAnUnavailableInputStillStopsTheRun()
    {
        var report = new UpgradeReport();
        using var app = new TempAppFolder();
        var pipeline = app.Pipeline(report, TestContext.Current.CancellationToken);
        var unavailable = Migration.Define(
            "lookup",
            _ => MigrationResult.Unavailable(UpgradeFinding.Failed("test.offline"))
        );
        var failed = Migration.Define(
            "verify",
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
        var skipped = Migration.Define("next", _ => new MigrationResult());

        await pipeline.Run([unavailable, failed, skipped]);

        Assert.Equal(MigrationStatus.Failed, pipeline.Status);
        Assert.Equal(["lookup", "verify"], report.Steps.Select(s => s.RuleId));
        Assert.Equal(UpgradeCheckStatus.NotRun, pipeline.Check("next", skipped).Status);
        Assert.Equal(["test.offline", "invalid"], report.Findings.Select(f => f.Code));
    }

    [Fact]
    public void HelpersCanContributeEditsToTheSameDecisionWithoutChangingTheOriginal()
    {
        var decisions = new List<UpgradeFinding> { UpgradeFinding.Manual("test.review") };
        var edits = new List<DocumentEdit> { new("file", null, [1]) };
        var result = new MigrationResult(decisions, edits: edits);
        decisions.Clear();
        edits.Clear();

        Assert.Equal(MigrationStatus.Manual, result.Status);
        Assert.Equal("test.review", Assert.Single(result.Findings).Code);
        Assert.Equal("file", Assert.Single(result.Edits).Path);
        var combined = result.WithAdditionalEdits([new DocumentEdit("second", null, [2])]);
        Assert.Equal(["file", "second"], combined.Edits.Select(edit => edit.Path));
        Assert.Single(result.Edits);
        Assert.Equal(result.Findings, combined.Findings);
        Assert.Equal(MigrationStatus.Manual, combined.Status);
        Assert.Throws<InvalidOperationException>(() =>
            MigrationResult.Unavailable(UpgradeFinding.Failed("test.offline")).WithAdditionalEdits(result.Edits)
        );
        Assert.Throws<InvalidOperationException>(() =>
            new MigrationResult([UpgradeFinding.Failed("test.failed")], edits: result.Edits)
        );
    }

    [Fact]
    public async Task AForwardReferenceIsRejectedBeforeTheFirstRuleRuns()
    {
        var report = new UpgradeReport();
        using var app = new TempAppFolder();
        var pipeline = app.Pipeline(report, TestContext.Current.CancellationToken);
        var first = Migration.Define("first", _ => new MigrationResult());
        var last = Migration.Define("last", _ => new MigrationResult());
        var second = Migration.Define("second", _ => new MigrationResult()).Requires(last).Requires(first);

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
        var pipeline = new MigrationPipeline(workspace.Journal, new UpgradeReport(), cancellation.Token);
        var migration = Migration.Define(
            "create",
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
        using var app = new TempAppFolder();
        var pipeline = app.Pipeline(new UpgradeReport(), CancellationToken.None);
        var migration = Migration.Define("same", _ => new MigrationResult());
        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.Run([migration, migration]));
    }
}
