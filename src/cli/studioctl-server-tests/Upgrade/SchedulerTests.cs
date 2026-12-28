using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

public sealed class SchedulerTests
{
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task MigrationsThatEditOneFileRunInTheOrderTheyAreListed()
    {
        var run = await UpgradeRun.Of(
            Names.App("a.json"),
            Names.Adds("one", Names.A),
            Names.Adds("two", Names.A),
            Names.Adds("three", Names.A)
        );

        Assert.Equal(["one", "two", "three"], Names.In(run, "a.json"));
        Assert.Equal(["one", "two", "three"], run.Steps.Select(step => step.Id));
        Assert.All(run.Steps, step => Assert.Equal([AppPath.Parse("a.json")], step.ChangedFiles));
    }

    [Fact]
    public async Task MigrationsThatDoNotWaitForEachOtherRunAtTheSameTime()
    {
        // Each waits for the other to have started, so they complete only if they run together.
        using var together = new Barrier(2);
        TestMigration Meets(string id, AppFile<FormsApplicationMetadataDocument> file) =>
            new(
                id,
                migration =>
                {
                    var edit = migration.Edits(file);
                    migration.Runs(run =>
                    {
                        if (!together.SignalAndWait(_patience, run.Token))
                            throw new TimeoutException("The other migration did not start.");
                        Names.Add(run.Open(edit) ?? throw new InvalidOperationException("No file."), id);
                    });
                }
            );

        var run = await UpgradeRun.Of(Names.App("a.json", "b.json"), Meets("one", Names.A), Meets("two", Names.B));

        Assert.All(run.Steps, step => Assert.Equal(StepStatus.Completed, step.Status));
        Assert.Equal(["one"], Names.In(run, "a.json"));
        Assert.Equal(["two"], Names.In(run, "b.json"));
    }

    [Fact]
    public async Task AMigrationDoesNotStartWhileOneItWaitsForRuns()
    {
        var running = 0;
        TestMigration Alone(string id) =>
            new(
                id,
                migration =>
                {
                    var edit = migration.Edits(Names.A);
                    migration.Runs(run =>
                    {
                        if (Interlocked.Increment(ref running) != 1)
                            throw new InvalidOperationException("Two migrations edit the file at once.");
                        // Leaves time for another migration to start, if the engine would let it.
                        run.Token.WaitHandle.WaitOne(20);
                        Names.Add(run.Open(edit) ?? throw new InvalidOperationException("No file."), id);
                        Interlocked.Decrement(ref running);
                    });
                }
            );

        var report = new Report();
        using var toolFolder = new ToolFolder();
        var scheduler = new Scheduler(
            MigrationGraph.Build([Alone("one"), Alone("two"), Alone("three")]),
            UpgradeRun.Snapshot(Names.App("a.json")),
            toolFolder,
            report,
            TestContext.Current.CancellationToken
        );

        await scheduler.Run();

        Assert.All(report.Steps, step => Assert.Equal(StepStatus.Completed, step.Status));
    }

    [Fact]
    public async Task TheStepsAreInTheListedOrderWhateverOrderTheMigrationsEndIn()
    {
        using var secondEnded = new ManualResetEventSlim();
        var first = new TestMigration(
            "first",
            migration =>
                migration.Runs(_ =>
                {
                    if (!secondEnded.Wait(_patience))
                        throw new TimeoutException("The other migration did not end.");
                })
        );
        var second = new TestMigration("second", migration => migration.Runs(_ => { }));

        var run = await UpgradeRun.Of(
            TestApp.Empty(),
            progress =>
            {
                if (progress is { Id: "second", State: not UpgradeProgressState.Started })
                    secondEnded.Set();
            },
            first,
            second
        );

        Assert.Equal(["first", "second"], run.Steps.Select(step => step.Id));
        var ended = run.Progress.Where(p => p.State != UpgradeProgressState.Started && p.Step is not null);
        Assert.Equal(["second", "first"], ended.Select(p => p.Id));
    }

    [Fact]
    public async Task AMigrationReadsTheAppAsEarlierMigrationsLeftItOrAsItWasBeforeTheUpgrade()
    {
        TestMigration Copies(string id, bool fromSource) =>
            new(
                id,
                migration =>
                {
                    var from = fromSource ? migration.ReadsSource(Names.A) : migration.Reads(Names.A);
                    var to = migration.Edits(fromSource ? Names.B : Names.C);
                    migration.Runs(run =>
                    {
                        var seen = Names.In(
                            (run.Read(from) ?? throw new InvalidOperationException("No file.")).Document
                        );
                        Names.Add(run.Open(to) ?? throw new InvalidOperationException("No file."), $"saw {seen.Count}");
                    });
                }
            );

        var run = await UpgradeRun.Of(
            Names.App("a.json", "b.json", "c.json"),
            Names.Adds("one", Names.A),
            Copies("before", fromSource: true),
            Copies("now", fromSource: false)
        );

        Assert.Equal(["saw 0"], Names.In(run, "b.json"));
        Assert.Equal(["saw 1"], Names.In(run, "c.json"));
    }

    [Fact]
    public async Task AFailedMigrationChangesNothingAndBlocksOnlyWhatRequiresIt()
    {
        var fails = new TestMigration(
            "fails",
            migration =>
            {
                var edit = migration.Edits(Names.A);
                migration.Runs(run =>
                {
                    Names.Add(run.Open(edit) ?? throw new InvalidOperationException("No file."), "half done");
                    throw new InvalidOperationException("It went wrong.");
                });
            }
        );

        var requiresIt = new TestMigration(
            "requires it",
            migration =>
            {
                migration.Requires("fails");
                var edit = migration.Edits(Names.A);
                migration.Runs(run =>
                    Names.Add(run.Open(edit) ?? throw new InvalidOperationException("No file."), "requires it")
                );
            }
        );

        var run = await UpgradeRun.Of(
            Names.App("a.json", "b.json"),
            fails,
            Names.Adds("after it", Names.A),
            requiresIt,
            Names.Adds("beside it", Names.B)
        );

        var failed = run.Step("fails");
        Assert.Equal(StepStatus.Failed, failed.Status);
        Assert.Empty(failed.ChangedFiles);
        Assert.Equal(("migration.failed", "It went wrong."), (failed.Findings[0].Code, failed.Findings[0].Message));
        Assert.Equal(StepStatus.Completed, run.Step("after it").Status);
        Assert.Equal(["after it"], Names.In(run, "a.json"));
        var blocked = run.Step("requires it");
        Assert.Equal(StepStatus.Blocked, blocked.Status);
        Assert.Equal(["fails"], blocked.BlockedBy);
        Assert.Empty(blocked.Findings);
        Assert.Equal(StepStatus.Completed, run.Step("beside it").Status);
        Assert.Equal(["beside it"], Names.In(run, "b.json"));
    }

    [Fact]
    public async Task AMigrationThatReportsAFailureChangesNothing()
    {
        var fails = new TestMigration(
            "fails",
            migration =>
            {
                var edit = migration.Edits(Names.A);
                migration.Runs(run =>
                {
                    Names.Add(run.Open(edit) ?? throw new InvalidOperationException("No file."), "half done");
                    run.Report(Finding.Failed("test.failed", "Could not do it."));
                });
            }
        );

        var run = await UpgradeRun.Of(Names.App("a.json"), fails);

        Assert.Empty(Names.In(run, "a.json"));
        Assert.Equal(StepStatus.Failed, run.Step("fails").Status);
    }

    [Fact]
    public async Task AMigrationWhoseRequirementDidNotCompleteSaysWhatItFoundAndChangesNothing()
    {
        var manual = new TestMigration(
            "manual",
            migration => migration.Runs(run => run.Report(Finding.Manual("test.manual", "Do this by hand.")))
        );
        TestMigration Requires(string id, string required, AppFile<FormsApplicationMetadataDocument> file) =>
            new(
                id,
                migration =>
                {
                    migration.Requires(required);
                    var edit = migration.Edits(file);
                    migration.Runs(run =>
                    {
                        Names.Add(run.Open(edit) ?? throw new InvalidOperationException("No file."), id);
                        run.Report(Finding.Changed("test.added", "Added a name."));
                        run.Report(Finding.Warning("test.seen", "Look at this."));
                    });
                }
            );

        var run = await UpgradeRun.Of(
            Names.App("a.json", "b.json"),
            manual,
            Requires("second", "manual", Names.A),
            Requires("third", "second", Names.B)
        );

        Assert.Equal(StepStatus.Manual, run.Step("manual").Status);
        Assert.Empty(Names.In(run, "a.json"));
        Assert.Empty(Names.In(run, "b.json"));
        foreach (var blocked in new[] { run.Step("second"), run.Step("third") })
        {
            Assert.Equal(StepStatus.Blocked, blocked.Status);
            Assert.Equal(["manual"], blocked.BlockedBy);
            Assert.Empty(blocked.ChangedFiles);
            Assert.Equal(["test.seen", "migration.notApplied"], blocked.Findings.Select(finding => finding.Code));
            Assert.Contains("'The manual'", blocked.Findings[1].Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMigrationThatFollowsAnotherWorksOnWhatItKeptAndIsBlockedOnlyWhenItWasNotKept(bool fails)
    {
        var earlier = new TestMigration(
            "earlier",
            migration =>
            {
                var edit = migration.Edits(Names.A);
                migration.Runs(run =>
                {
                    Names.Add(run.Open(edit) ?? throw new InvalidOperationException("No file."), "earlier");
                    if (fails)
                        throw new InvalidOperationException("It went wrong.");
                    run.Report(Finding.Manual("test.manual", "Do this by hand."));
                });
            }
        );
        var follows = new TestMigration(
            "follows",
            migration =>
            {
                migration.Follows("earlier");
                var edit = migration.Edits(Names.A);
                migration.Runs(run =>
                    Names.Add(run.Open(edit) ?? throw new InvalidOperationException("No file."), "follows")
                );
            }
        );

        var run = await UpgradeRun.Of(Names.App("a.json"), earlier, follows);

        Assert.Equal(fails ? StepStatus.Failed : StepStatus.Manual, run.Step("earlier").Status);
        Assert.Equal(fails ? StepStatus.Blocked : StepStatus.Completed, run.Step("follows").Status);
        Assert.Equal(fails ? ["earlier"] : [], run.Step("follows").BlockedBy);
        Assert.Equal(fails ? [] : ["earlier", "follows"], Names.In(run, "a.json"));
    }

    [Fact]
    public async Task ABlockedMigrationNamesReadingTheAppWhenAnUnreadableFileCausedIt()
    {
        var second = new TestMigration(
            "second",
            migration =>
            {
                migration.Requires("first");
                var edit = migration.Edits(Names.B);
                migration.Runs(run =>
                    Names.Add(run.Open(edit) ?? throw new InvalidOperationException("No file."), "second")
                );
            }
        );

        var run = await UpgradeRun.Of(
            Names.App("b.json").WithFile("a.json", "not json"),
            Names.Adds("first", Names.A),
            second
        );

        var blocked = run.Step("second");
        Assert.Equal(StepStatus.Blocked, blocked.Status);
        Assert.Equal(["app.read"], blocked.BlockedBy);
        var finding = Assert.Single(blocked.Findings);
        Assert.Equal("migration.notApplied", finding.Code);
        Assert.Contains("because 'Reading the app' did not complete", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABlockedMigrationNamesADerivedValueWhenItCausedIt()
    {
        var project = Derived.ByTools<string>(
            "test.value",
            "The value",
            (_, _) => throw new InvalidOperationException("Boom.")
        );
        var first = new TestMigration(
            "first",
            migration =>
            {
                migration.Needs(project);
                migration.Runs(_ => { });
            }
        );
        var second = new TestMigration(
            "second",
            migration =>
            {
                migration.Requires("first");
                var edit = migration.Edits(Names.B);
                migration.Runs(run =>
                    Names.Add(run.Open(edit) ?? throw new InvalidOperationException("No file."), "second")
                );
            }
        );

        var run = await UpgradeRun.Of(Names.App("b.json"), first, second);

        var blocked = run.Step("second");
        Assert.Equal(StepStatus.Blocked, blocked.Status);
        Assert.Equal(["test.value"], blocked.BlockedBy);
        var finding = Assert.Single(blocked.Findings);
        Assert.Equal("migration.notApplied", finding.Code);
        Assert.Contains("because 'The value' did not complete", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMigrationThatDidNotApplyDoesNotBlockALaterOneThatOnlySharesItsFiles(bool fails)
    {
        var manual = new TestMigration(
            "manual",
            migration => migration.Runs(run => run.Report(Finding.Manual("test.manual", "Do this by hand.")))
        );
        var reads = new TestMigration(
            "reads",
            migration =>
            {
                if (!fails)
                    migration.Requires("manual");
                migration.Reads(Names.A);
                var edit = migration.Edits(Names.B);
                migration.Runs(run =>
                {
                    Names.Add(run.Open(edit) ?? throw new InvalidOperationException("No file."), "reads");
                    if (fails)
                        throw new InvalidOperationException("It went wrong.");
                });
            }
        );

        var run = await UpgradeRun.Of(
            Names.App("a.json", "b.json"),
            manual,
            reads,
            Names.Adds("edits what was read", Names.A),
            Names.Adds("edits what was edited", Names.B)
        );

        Assert.Equal(fails ? StepStatus.Failed : StepStatus.Blocked, run.Step("reads").Status);
        Assert.Equal(StepStatus.Completed, run.Step("edits what was read").Status);
        Assert.Equal(["edits what was read"], Names.In(run, "a.json"));
        Assert.Equal(StepStatus.Completed, run.Step("edits what was edited").Status);
        Assert.Equal(["edits what was edited"], Names.In(run, "b.json"));
    }

    [Theory]
    [InlineData("not json", "file.unreadable")]
    [InlineData("""{"dataTypes":{}}""", "file.unreadablePart")]
    public async Task AFileThatCannotBeReadIsReportedOnceAndBlocksTheMigrationsThatDeclaredIt(
        string content,
        string code
    )
    {
        var ran = new List<string>();
        TestMigration Uses(string id, bool edits) =>
            new(
                id,
                migration =>
                {
                    if (edits)
                        migration.Edits(Names.A);
                    else
                        migration.ReadsSource(Names.A);
                    migration.Runs(_ => ran.Add(id));
                }
            );

        var run = await UpgradeRun.Of(
            Names.App("b.json").WithFile("a.json", content),
            Uses("edits it", edits: true),
            Uses("reads it", edits: false),
            Names.Adds("beside it", Names.B)
        );

        Assert.Empty(ran);
        Assert.Equal(["app.read", "edits it", "reads it", "beside it"], run.Steps.Select(step => step.Id));
        var reading = run.Step("app.read");
        Assert.Equal(StepStatus.Manual, reading.Status);
        var finding = Assert.Single(reading.Findings);
        Assert.Equal((code, FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Contains("a.json", finding.Message, StringComparison.Ordinal);
        foreach (var blocked in new[] { run.Step("edits it"), run.Step("reads it") })
        {
            Assert.Equal(StepStatus.Blocked, blocked.Status);
            Assert.Equal(["app.read"], blocked.BlockedBy);
        }
        Assert.Equal(StepStatus.Completed, run.Step("beside it").Status);
    }

    [Fact]
    public async Task AMigrationReachesOnlyTheFilesItDeclared()
    {
        FileEdit<FormsApplicationMetadataDocument>? declaredByAnother = null;
        var declares = new TestMigration(
            "declares",
            migration =>
            {
                declaredByAnother = migration.Edits(Names.A);
                migration.Runs(_ => { });
            }
        );
        var borrows = new TestMigration(
            "borrows",
            migration =>
                migration.Runs(run =>
                    run.Open(declaredByAnother ?? throw new InvalidOperationException("Not declared yet."))
                )
        );

        var run = await UpgradeRun.Of(Names.App("a.json"), declares, borrows);

        var step = run.Step("borrows");
        Assert.Equal(StepStatus.Failed, step.Status);
        Assert.Contains("did not declare", Assert.Single(step.Findings).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AMigrationThatChangesItsOwnResultIsFoundByRunningItAgain()
    {
        var appends = Names.Appends();
        using var toolFolder = new ToolFolder();
        var scheduler = new Scheduler(
            MigrationGraph.Build([Names.Adds("settles", Names.B), appends]),
            UpgradeRun.Snapshot(Names.App("a.json", "b.json")),
            toolFolder,
            new Report(),
            TestContext.Current.CancellationToken
        );

        var schedule = await scheduler.Run();
        var again = await scheduler.ChangesOnSecondRun(schedule.Result);

        Assert.Equal([new SecondRunIssue("appends", [AppPath.Parse("a.json")])], again);
    }

    [Fact]
    public async Task ACancelledUpgradeStops()
    {
        using var cancel = new CancellationTokenSource();
        var cancels = new TestMigration("cancels", migration => migration.Runs(_ => cancel.Cancel()));
        using var toolFolder = new ToolFolder();
        var scheduler = new Scheduler(
            MigrationGraph.Build([cancels, Names.Adds("never", Names.A)]),
            UpgradeRun.Snapshot(Names.App("a.json")),
            toolFolder,
            new Report(),
            cancel.Token
        );

        await Assert.ThrowsAnyAsync<OperationCanceledException>(scheduler.Run);
    }
}
