using System.Collections.Concurrent;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

/// <summary>
/// A derived value is worked out once, as a step of the upgrade, before the migrations that need it run. Without a
/// value they run and do without. When working it out fails, they are blocked.
/// </summary>
public sealed class DerivedTests
{
    private static readonly TestApp _app = TestApp.Empty().WithFile("App/A.cs", "class A { }\n");

    // A migration that needs the value through the C# files it declares, and says whether the files have semantics.
    private static TestMigration Needs(
        string id,
        Derived<ProjectAnalysis> project,
        ConcurrentQueue<bool>? compiled = null
    ) =>
        new(
            id,
            migration =>
            {
                var code = migration.Reads(new CSharpFiles("App/**/*.cs", compiledAs: project));
                migration.Runs(run =>
                {
                    if (compiled is null)
                        return;
                    foreach (var file in run.Read(code))
                        compiled.Enqueue(file.Semantics is not null);
                });
            }
        );

    [Fact]
    public async Task ItIsWorkedOutOnceForEveryMigrationThatNeedsIt()
    {
        var times = 0;
        var project = Derived.ByTools<ProjectAnalysis>(
            "test.project",
            "The project",
            (_, _) =>
            {
                Interlocked.Increment(ref times);
                return Task.FromResult<ProjectAnalysis?>(new ProjectAnalysis(TestProject.Referencing(), null));
            }
        );
        var first = new ConcurrentQueue<bool>();
        var second = new ConcurrentQueue<bool>();

        var run = await UpgradeRun.Of(_app, Needs("first", project, first), Needs("second", project, second));

        Assert.Equal(1, times);
        Assert.Equal([true, true], first);
        Assert.Equal([true, true], second);
        Assert.Equal(["first", "second"], run.Steps.Select(step => step.Id));
        Assert.Equal(
            [UpgradeProgressState.Started, UpgradeProgressState.Completed],
            run.Progress.Where(told => told.Id == "test.project").Select(told => told.State)
        );
    }

    [Fact]
    public async Task WhatItReportsIsAStepBeforeTheMigrationsAndWithoutAValueTheyDoWithout()
    {
        var project = Derived.ByTools<ProjectAnalysis>(
            "test.project",
            "The project",
            (run, _) =>
            {
                run.Report(Finding.Warning("project.notLoaded", "The project could not be loaded."));
                return Task.FromResult<ProjectAnalysis?>(null);
            }
        );
        var compiled = new ConcurrentQueue<bool>();

        var run = await UpgradeRun.Of(_app, Needs("needs", project, compiled));

        Assert.Equal(["test.project", "needs"], run.Steps.Select(step => step.Id));
        Assert.Equal(StepStatus.Completed, run.Step("test.project").Status);
        Assert.Equal(["project.notLoaded"], run.Step("test.project").Findings.Select(finding => finding.Code));
        Assert.Equal(StepStatus.Completed, run.Step("needs").Status);
        Assert.Equal([false, false], compiled);
    }

    [Fact]
    public async Task WhenWorkingItOutFailsTheMigrationsThatNeedItAreBlockedAndTheOthersRun()
    {
        var project = Derived.ByTools<ProjectAnalysis>(
            "test.project",
            "The project",
            (_, _) => throw new InvalidOperationException("No SDK.")
        );
        var compiled = new ConcurrentQueue<bool>();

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
        var project = Derived.ByTools<ProjectAnalysis>(
            "test.project",
            "The project",
            (_, _) => throw new InvalidOperationException("Not asked for.")
        );
        var compiled = new ConcurrentQueue<bool>();

        var run = await UpgradeRun.Of(
            UpgradeRun.Snapshot(_app).WithAnalysis(project, TestProject.Referencing()),
            Needs("needs", project, compiled)
        );

        Assert.Equal(["needs"], run.Steps.Select(step => step.Id));
        Assert.Equal([true, true], compiled);
    }
}
