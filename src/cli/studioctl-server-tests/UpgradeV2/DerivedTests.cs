using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

/// <summary>
/// A derived value is worked out once, as a step of the upgrade, before the migrations that need it run. Without a
/// value they run and do without. When working it out fails, they are blocked.
/// </summary>
public sealed class DerivedTests
{
    private static readonly TestApp _app = TestApp.Empty().WithFile("App/A.cs", "class A { }\n");

    // A migration that needs the value through the C# files it declares, and says whether the files have semantics.
    private static TestMigration Needs(string id, Derived<CSharpProject> project, List<bool>? compiled = null) =>
        new(
            id,
            migration =>
            {
                var code = migration.Reads(new CSharpFiles("App/**/*.cs", compiledAs: project));
                migration.Runs(run => compiled?.AddRange(run.Read(code).Select(file => file.Semantics is not null)));
            }
        );

    [Fact]
    public async Task ItIsWorkedOutOnceForEveryMigrationThatNeedsIt()
    {
        var times = 0;
        var project = new Derived<CSharpProject>(
            "test.project",
            "The project",
            _ =>
            {
                Interlocked.Increment(ref times);
                return Task.FromResult<CSharpProject?>(TestProject.Referencing());
            }
        );
        var compiled = new List<bool>();

        var run = await UpgradeRun.Of(_app, Needs("first", project, compiled), Needs("second", project, compiled));

        Assert.Equal(1, times);
        Assert.Equal([true], compiled.Distinct());
        Assert.Equal(["first", "second"], run.Steps.Select(step => step.Id));
        Assert.Equal(
            [UpgradeProgressState.Started, UpgradeProgressState.Completed],
            run.Progress.Where(told => told.Id == "test.project").Select(told => told.State)
        );
    }

    [Fact]
    public async Task WhatItReportsIsAStepBeforeTheMigrationsAndWithoutAValueTheyDoWithout()
    {
        var project = new Derived<CSharpProject>(
            "test.project",
            "The project",
            run =>
            {
                run.Report(Finding.Warning("project.notLoaded", "The project could not be loaded."));
                return Task.FromResult<CSharpProject?>(null);
            }
        );
        var compiled = new List<bool>();

        var run = await UpgradeRun.Of(_app, Needs("needs", project, compiled));

        Assert.Equal(["test.project", "needs"], run.Steps.Select(step => step.Id));
        Assert.Equal(StepStatus.Completed, run.Step("test.project").Status);
        Assert.Equal(["project.notLoaded"], run.Step("test.project").Findings.Select(finding => finding.Code));
        Assert.Equal(StepStatus.Completed, run.Step("needs").Status);
        Assert.Equal([false], compiled.Distinct());
    }

    [Fact]
    public async Task WhenWorkingItOutFailsTheMigrationsThatNeedItAreBlockedAndTheOthersRun()
    {
        var project = new Derived<CSharpProject>(
            "test.project",
            "The project",
            _ => throw new InvalidOperationException("No SDK.")
        );
        var compiled = new List<bool>();

        var run = await UpgradeRun.Of(
            Names.App("a.json").WithFile("App/A.cs", "class A { }\n"),
            Needs("needs", project, compiled),
            Names.Adds("other", Names.A)
        );

        var failed = run.Step("test.project");
        Assert.Equal(StepStatus.Failed, failed.Status);
        Assert.Equal(["derived.failed"], failed.Findings.Select(finding => finding.Code));
        Assert.Contains("No SDK.", failed.Findings[0].Message, StringComparison.Ordinal);
        Assert.Equal(StepStatus.Blocked, run.Step("needs").Status);
        Assert.Equal(["test.project"], run.Step("needs").BlockedBy);
        Assert.Empty(compiled);
        Assert.Equal(StepStatus.Completed, run.Step("other").Status);
    }

    [Fact]
    public async Task AValueAtHandIsNotWorkedOut()
    {
        var project = new Derived<CSharpProject>(
            "test.project",
            "The project",
            _ => throw new InvalidOperationException("Not asked for.")
        );
        var compiled = new List<bool>();

        var run = await UpgradeRun.Of(
            UpgradeRun.Snapshot(_app).Given(project, TestProject.Referencing()),
            Needs("needs", project, compiled)
        );

        Assert.Equal(["needs"], run.Steps.Select(step => step.Id));
        Assert.Equal([true], compiled.Distinct());
    }
}

/// <summary>
/// A derived value that depends on files migrations edit is worked out for the app as the migration that needs it
/// sees it, and again only when those files have changed.
/// </summary>
public sealed class DerivedFromFilesTests
{
    private static readonly AppPath _a = AppPath.Parse("a.json");

    // The text of a.json as a tool finds it in the folder, and how many times it was asked for.
    private static (Derived<string> Value, Func<int> Times) TextOfA()
    {
        var times = 0;
        var value = Derived.ByTools<string>(
            "test.text",
            "Reading a.json",
            [Names.A],
            async (run, folder) =>
            {
                Interlocked.Increment(ref times);
                return await File.ReadAllTextAsync(folder.File(_a), run.Token);
            }
        );
        return (value, () => times);
    }

    private static TestMigration Sees(string id, Derived<string> value, List<string> seen) =>
        new(
            id,
            migration =>
            {
                var text = migration.Needs(value);
                migration.Runs(run => seen.Add($"{id}: {Names.In(Parsed(run.Get(text)))}"));
            }
        );

    private static FormsApplicationMetadataDocument Parsed(string? text) =>
        FormsApplicationMetadataDocument.TryParse(TextContent.From(text ?? ""), out var document, out _)
            ? document
            : throw new InvalidOperationException("Not a list of names.");

    [Fact]
    public async Task ItIsWorkedOutForTheAppAsTheMigrationSeesItAndAgainOnlyWhenItsFilesChanged()
    {
        var (text, times) = TextOfA();
        var seen = new List<string>();

        var run = await UpgradeRun.Of(
            Names.App("a.json", "b.json"),
            Sees("before", text, seen),
            Names.Adds("adds", Names.A),
            Sees("after", text, seen),
            Names.Adds("elsewhere", Names.B),
            Sees("later", text, seen)
        );

        // The first migration sees the file as it was, and on the second run, which is on the result, as it is then.
        Assert.Equal(["after: [adds]", "before: []", "before: [adds]", "later: [adds]"], seen.Distinct().Order());
        // Once for the app before the edit and once after it. Not for the edit of another file, and not for the
        // second run on the result, which has the files the last one was worked out from.
        Assert.Equal(2, times());
        Assert.All(run.Steps, step => Assert.Equal(StepStatus.Completed, step.Status));
    }

    [Fact]
    public void AMigrationThatNeedsItReadsTheFilesItIsWorkedOutFrom()
    {
        var (text, _) = TextOfA();

        var graph = MigrationGraph.Build([
            Names.Adds("adds", Names.A),
            Sees("needs", text, []),
            Names.Adds("elsewhere", Names.B),
            Names.Adds("again", Names.A),
        ]);

        Assert.Equal([0], graph.WaitsFor(1).Select(wait => wait.Migration));
        Assert.Empty(graph.WaitsFor(2));
        Assert.Equal([0, 1], graph.WaitsFor(3).Select(wait => wait.Migration));
    }

    [Fact]
    public async Task WhenWorkingItOutFailsForTheAppAMigrationSeesThatMigrationIsBlocked()
    {
        var value = Derived.ByTools<string>(
            "test.text",
            "Reading a.json",
            [Names.A],
            (_, folder) =>
                File.ReadAllText(folder.File(_a)).Contains("adds", StringComparison.Ordinal)
                    ? throw new InvalidOperationException("Too many names.")
                    : Task.FromResult<string?>("few")
        );
        var seen = new List<string>();
        var sees = (string id) =>
            new TestMigration(
                id,
                migration =>
                {
                    var text = migration.Needs(value);
                    migration.Runs(run => seen.Add($"{id}: {run.Get(text)}"));
                }
            );

        var scheduler = new SchedulerRun(
            Names.App("a.json"),
            sees("before"),
            Names.Adds("adds", Names.A),
            sees("after")
        );
        var steps = await scheduler.Steps();

        Assert.Equal(["before: few"], seen);
        Assert.Equal(StepStatus.Blocked, steps.Single(step => step.Id == "after").Status);
        Assert.Equal(["test.text"], steps.Single(step => step.Id == "after").BlockedBy);
        Assert.Equal(StepStatus.Failed, steps.Single(step => step.Id == "test.text").Status);
    }

    // Runs migrations without the second run, which a value that fails for the result cannot be worked out for.
    private sealed class SchedulerRun(TestApp app, params IMigration[] migrations)
    {
        public async Task<ValueList<UpgradeStep>> Steps()
        {
            var report = new Report();
            using var toolFolder = new ToolFolder();
            await new Scheduler(
                MigrationGraph.Build(migrations),
                UpgradeRun.Snapshot(app),
                toolFolder,
                report,
                TestContext.Current.CancellationToken
            ).Run();
            return report.Steps;
        }
    }
}
