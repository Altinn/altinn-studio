using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class UpgradeEngineTests
{
    private sealed class TestUpgrade(params IMigration[] migrations) : IUpgrade
    {
        public Finding? Refusal { get; init; }
        public Finding? Problem { get; init; }

        public Task<Finding?> Preflight(string appFolder, CancellationToken token) => Task.FromResult(Refusal);

        public IReadOnlyList<IMigration> Migrations(AppDescription source) => migrations;

        public Finding? Verify(AppDescription before, AppDescription after) => Problem;
    }

    private static Task<UpgradePlan> Plan(AppFolder app, IUpgrade upgrade, Action<UpgradeProgress>? progress = null) =>
        new UpgradeEngine().Plan(
            new UpgradeRequest(app.Root, upgrade),
            progress,
            TestContext.Current.CancellationToken
        );

    [Fact]
    public async Task PlanningLeavesTheAppAsItIsAndApplyingChangesIt()
    {
        var before = TaskBindingApps.Legacy.ReadText(AppPaths.Metadata);
        using var app = new AppFolder(TaskBindingApps.Legacy);

        var plan = await Plan(app, new V8ToV9Upgrade());

        Assert.Equal(UpgradeOutcome.Completed, plan.Outcome);
        Assert.Null(plan.Problem);
        Assert.Equal([new FileChange(AppPath.Parse(AppPaths.Metadata), ["app.dataTypeTaskIds"])], plan.Changes);
        Assert.Equal(before, app.Text(AppPaths.Metadata));
        Assert.True(plan.CanApply);

        var applied = new List<AppPath>();
        plan.Apply(applied.Add, TestContext.Current.CancellationToken);

        Assert.Equal("""{"dataTypes":[{"id":"model","taskIds":["Task_1"]}]}""", app.Text(AppPaths.Metadata));
        Assert.Equal([AppPath.Parse(AppPaths.Metadata)], applied);
        Assert.False(plan.CanApply);
        Assert.Throws<InvalidOperationException>(() => plan.Apply(token: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AFileChangedByTwoMigrationsNamesBothInOrder()
    {
        using var app = new AppFolder(Names.App("a.json", "b.json"));

        var plan = await Plan(
            app,
            new TestUpgrade(Names.Adds("one", Names.A), Names.Adds("other", Names.B), Names.Adds("two", Names.A))
        );
        plan.Apply(token: TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                new FileChange(AppPath.Parse("a.json"), ["one", "two"]),
                new FileChange(AppPath.Parse("b.json"), ["other"]),
            ],
            plan.Changes
        );
        Assert.Contains("""["one", "two"]""", app.Text("a.json"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ManualWorkIsAnOutcomeAndWhatCouldBeDoneCanBeApplied()
    {
        using var app = new AppFolder(
            TaskBindingApps.Legacy.WithFile(
                AppPaths.Metadata,
                """{"dataTypes":[{"id":"a","taskId":"Task_1"},{"id":"b","taskId":"Task_1","taskIds":["Task_2"]}]}"""
            )
        );

        var plan = await Plan(app, new V8ToV9Upgrade());
        plan.Apply(token: TestContext.Current.CancellationToken);

        Assert.Equal(UpgradeOutcome.Manual, plan.Outcome);
        Assert.Equal(
            """{"dataTypes":[{"id":"a","taskIds":["Task_1"]},{"id":"b","taskId":"Task_1","taskIds":["Task_2"]}]}""",
            app.Text(AppPaths.Metadata)
        );
    }

    [Fact]
    public async Task AnAppThatNeedsNoChangeGivesAPlanThatChangesNothing()
    {
        using var app = new AppFolder(TestApp.MinimalV8());

        var plan = await Plan(app, new V8ToV9Upgrade());

        Assert.Equal(UpgradeOutcome.Completed, plan.Outcome);
        Assert.Empty(plan.Changes);
    }

    [Fact]
    public async Task ARefusedUpgradeDoesNotStart()
    {
        using var app = new AppFolder(Names.App("a.json"));
        var refusal = Finding.Failed("test.refused", "Not this app.");
        var progress = new List<UpgradeProgress>();

        var plan = await Plan(app, new TestUpgrade(Names.Adds("one", Names.A)) { Refusal = refusal }, progress.Add);

        Assert.Equal((UpgradeOutcome.Refused, refusal), (plan.Outcome, plan.Problem));
        Assert.False(plan.CanApply);
        Assert.Empty(plan.Steps);
        Assert.Empty(progress);
    }

    [Fact]
    public async Task AFailedMigrationLeavesNothingToApply()
    {
        using var app = new AppFolder(Names.App("a.json", "b.json"));
        var fails = new TestMigration("fails", migration => migration.Runs(_ => throw new IOException("Broken.")));

        var plan = await Plan(app, new TestUpgrade(Names.Adds("one", Names.A), fails));

        Assert.Equal(UpgradeOutcome.Failed, plan.Outcome);
        Assert.False(plan.CanApply);
        Assert.Empty(plan.Changes);
        Assert.Equal(["one", "fails"], plan.Steps.Select(step => step.Id));
    }

    [Fact]
    public async Task AnUpgradeThatChangesItsOwnResultFails()
    {
        using var app = new AppFolder(Names.App("a.json"));
        var appends = new TestMigration(
            "appends",
            migration =>
            {
                var edit = migration.Edits(Names.A);
                migration.Runs(run =>
                {
                    var file = run.Open(edit) ?? throw new InvalidOperationException("No file.");
                    var names = Names.In(file.Document);
                    new V9ApplicationMetadataWriter(file.Edit).SetTaskIds(
                        file.Document.DataTypes[0],
                        [.. names, "more"]
                    );
                });
            }
        );
        var progress = new List<UpgradeProgress>();

        var plan = await Plan(app, new TestUpgrade(appends), progress.Add);

        Assert.Equal(UpgradeOutcome.Failed, plan.Outcome);
        Assert.Equal("upgrade.notStable", plan.Problem?.Code);
        Assert.Contains("'The appends' changes a.json", plan.Problem?.Message, StringComparison.Ordinal);
        Assert.False(plan.CanApply);
        Assert.Equal(("upgrade.verify", UpgradeProgressState.Failed), (progress[^1].Id, progress[^1].State));
    }

    [Fact]
    public async Task TheUpgradeChecksTheAppBeforeAndAfter()
    {
        using var app = new AppFolder(TestApp.MinimalV8());
        var problem = Finding.Failed("test.wrong", "Not what was meant.");

        var plan = await Plan(app, new TestUpgrade { Problem = problem });

        Assert.Equal((UpgradeOutcome.Failed, problem), (plan.Outcome, plan.Problem));
        Assert.False(plan.CanApply);
    }

    [Fact]
    public async Task APlanIsNotAppliedToAFileThatChangedSinceItWasMade()
    {
        using var app = new AppFolder(Names.App("a.json", "b.json"));
        var plan = await Plan(app, new TestUpgrade(Names.Adds("one", Names.A), Names.Adds("two", Names.B)));
        var changed = Names.None + "\n";
        app.Write("b.json", changed);

        Assert.Throws<IOException>(() => plan.Apply(token: TestContext.Current.CancellationToken));

        Assert.Equal(Names.None, app.Text("a.json"));
        Assert.Equal(changed, app.Text("b.json"));
    }

    [Fact]
    public async Task AnAppThatCannotBeReadFromDiskFails()
    {
        using var app = new AppFolder(Names.App("a.json"));
        File.CreateSymbolicLink(app.PathOf("link.json"), app.PathOf("a.json"));

        var plan = await Plan(app, new TestUpgrade(Names.Adds("one", Names.A)));

        Assert.Equal((UpgradeOutcome.Failed, "upgrade.interrupted"), (plan.Outcome, plan.Problem?.Code));
    }
}
