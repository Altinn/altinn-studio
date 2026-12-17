using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

public sealed class UpgradeEngineTests
{
    private static Task<UpgradePlan> Plan(AppFolder app, IUpgrade upgrade, Action<UpgradeProgress>? progress = null) =>
        new UpgradeEngine().Plan(
            new UpgradeRequest(app.Root, upgrade),
            progress,
            TestContext.Current.CancellationToken
        );

    private static V8ToV9Upgrade UpgradeWithoutSdkCheck() =>
        new((_, minimum, _) => Task.FromResult<DotnetSdk>(new DotnetSdk.Compatible(minimum)));

    // Launch settings, Dockerfile and a project the upgrade has nothing to change in, so that a test sees only the
    // changes it is about, with an empty NuGet configuration so package discovery stays offline.
    private static TestApp Settled(TestApp app) =>
        app.WithFile("NuGet.Config", "<configuration><packageSources><clear /></packageSources></configuration>")
            .WithFile(AppPaths.Dockerfile, "FROM mcr.microsoft.com/dotnet/sdk:11.0-alpine AS build\n")
            .WithFile(
                AppPaths.App + "/" + AppPaths.LaunchSettingsInProject,
                """{"profiles":{"App":{"commandName":"Project","dotnetRunMessages":true}}}"""
            )
            .WithFile(
                AppPaths.Project,
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup><TargetFramework>net11.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
                  <ItemGroup><Using Include="Altinn.App.Core.Features" /></ItemGroup>
                  <ItemGroup><ProjectReference Include="../src/Altinn.App.Api/Altinn.App.Api.csproj" /></ItemGroup>
                </Project>
                """
            );

    [Fact]
    public async Task ProjectAndPackageDiagnosticsNamePathsInTheApp()
    {
        using var app = new AppFolder(
            TestApp
                .Empty()
                .WithFile(
                    "NuGet.Config",
                    """<configuration><packageSources><clear /><add key="local" value="packages" /></packageSources></configuration>"""
                )
                .WithFile(
                    AppPaths.Project,
                    """
                    <Project Sdk="Microsoft.NET.Sdk">
                      <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                      <ItemGroup><PackageReference Include="Missing.Example.Package" Version="1.0.0" /></ItemGroup>
                    </Project>
                    """
                )
        );
        var migration = new TestMigration(
            "project",
            migration =>
            {
                migration.Needs(V8Code.Analysis);
                migration.Needs(V9Packages.Value);
                migration.Runs(_ => { });
            }
        );
        var progress = new List<UpgradeProgress>();

        var plan = await Plan(app, new TestUpgrade(migration), progress.Add);

        var findings = plan.Steps.SelectMany(step => step.Findings).ToList();
        Assert.Contains(
            findings,
            f => f.Code == "analysis.syntax" && f.Message.Contains(app.Root, StringComparison.Ordinal)
        );
        Assert.Contains(
            findings,
            f =>
                f.Code == "project.packageNotRead"
                && f.Message.Contains(app.PathOf("packages"), StringComparison.Ordinal)
        );
        var reported = progress.Select(p => p.Step).OfType<UpgradeStep>().SelectMany(step => step.Findings);
        Assert.Equal(
            findings.OrderBy(f => f.Message, StringComparer.Ordinal),
            reported.OrderBy(f => f.Message, StringComparer.Ordinal)
        );
    }

    [Fact]
    public async Task PlanningLeavesTheAppAsItIsAndApplyingChangesIt()
    {
        var legacy = TaskBindingApps.Legacy.WithFile(
            AppPaths.Metadata,
            """{"id":"ttd/app","dataTypes":[{"id":"model","taskId":"Task_1"}]}"""
        );
        var before = legacy.ReadText(AppPaths.Metadata);
        using var app = new AppFolder(Settled(legacy));

        var plan = await Plan(app, UpgradeWithoutSdkCheck());

        Assert.Equal(UpgradeOutcome.Completed, plan.Outcome);
        Assert.Null(plan.Problem);
        Assert.Equal(
            [new FileChange(AppPath.Parse(AppPaths.Metadata), FileOperation.Replace, ["app.dataTypeTaskIds"])],
            plan.Changes
        );
        Assert.Equal(before, app.Text(AppPaths.Metadata));
        Assert.True(plan.CanApply);

        var applied = new List<AppPath>();
        plan.Apply(applied.Add, TestContext.Current.CancellationToken);

        Assert.Equal(
            """{"id":"ttd/app","dataTypes":[{"id":"model","taskIds":["Task_1"]}]}""",
            app.Text(AppPaths.Metadata)
        );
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
                new FileChange(AppPath.Parse("a.json"), FileOperation.Replace, ["one", "two"]),
                new FileChange(AppPath.Parse("b.json"), FileOperation.Replace, ["other"]),
            ],
            plan.Changes
        );
        Assert.Contains("""["one","two"]""", app.Text("a.json"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ManualWorkIsAnOutcomeAndWhatCouldBeDoneCanBeApplied()
    {
        using var app = new AppFolder(
            Settled(TaskBindingApps.Legacy)
                .WithFile(
                    AppPaths.Metadata,
                    """{"dataTypes":[{"id":"a","taskId":"Task_1"},{"id":"b","taskId":"Task_1","taskIds":["Task_2"]}]}"""
                )
        );

        var plan = await Plan(app, UpgradeWithoutSdkCheck());
        plan.Apply(token: TestContext.Current.CancellationToken);

        Assert.Equal(UpgradeOutcome.Manual, plan.Outcome);
        Assert.Equal(
            """{"dataTypes":[{"id":"a","taskIds":["Task_1"]},{"id":"b","taskId":"Task_1","taskIds":["Task_2"]}]}""",
            app.Text(AppPaths.Metadata)
        );
    }

    private const string LockPath = "App/packages.lock.json";
    private const string OldLock = """{"version":1,"dependencies":{"net8.0":{}}}""";

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task TheFinalRestoreRefreshesOnlyAnExistingLockFile(bool locked, bool hasLock)
    {
        var source = Settled(TestApp.MinimalV8());
        var project = source
            .ReadText(AppPaths.Project)
            .Replace("net11.0", "net8.0", StringComparison.Ordinal)
            .Replace(
                "</PropertyGroup>",
                $"<RestorePackagesWithLockFile>true</RestorePackagesWithLockFile><RestoreLockedMode>{locked}</RestoreLockedMode></PropertyGroup>",
                StringComparison.Ordinal
            );
        source = source.WithFile(AppPaths.Project, project);
        using var app = new AppFolder(hasLock ? source.WithFile(LockPath, OldLock) : source);

        var plan = await Plan(app, UpgradeWithoutSdkCheck());

        Assert.Equal(UpgradeOutcome.Completed, plan.Outcome);
        if (hasLock)
        {
            Assert.Equal(OldLock, app.Text(LockPath));
            var step = plan.Steps[^1];
            Assert.Equal("project.lockFiles", step.Id);
            Assert.Equal(LockPath, Assert.Single(step.ChangedFiles).Value);
            Assert.Equal(FindingKind.Changed, Assert.Single(step.Findings).Kind);
            var change = Assert.Single(plan.Changes, c => c.Path.Value == LockPath);
            Assert.Equal(FileOperation.Replace, change.Operation);
            Assert.Equal(step.Id, Assert.Single(change.ChangedBy));
        }
        else
            Assert.DoesNotContain(plan.Changes, c => c.Path.Value == LockPath);

        plan.Apply(token: TestContext.Current.CancellationToken);

        if (hasLock)
        {
            Assert.Contains("net11.0", app.Text(LockPath));
            Assert.DoesNotContain("net8.0", app.Text(LockPath));
        }
        else
            Assert.False(File.Exists(app.PathOf(LockPath)));
    }

    [Fact]
    public async Task AFailedRestoreOfThePlannedProjectLeavesTheEditsForThePerson()
    {
        var source = Settled(TestApp.MinimalV8());
        var original = source
            .ReadText(AppPaths.Project)
            .Replace("net11.0", "net8.0", StringComparison.Ordinal)
            .Replace(
                "</Project>",
                """
                <ItemGroup Condition="'$(TargetFramework)' == 'net11.0'">
                  <PackageReference Include="Missing.Example.Package" Version="1.0.0" />
                </ItemGroup>
                </Project>
                """,
                StringComparison.Ordinal
            );
        using var app = new AppFolder(source.WithFile(AppPaths.Project, original).WithFile(LockPath, OldLock));
        var progress = new List<UpgradeProgress>();

        var plan = await Plan(app, UpgradeWithoutSdkCheck(), progress.Add);

        Assert.Equal(UpgradeOutcome.Manual, plan.Outcome);
        Assert.True(plan.CanApply);
        var step = plan.Steps[^1];
        Assert.Equal(("upgrade.verify", StepStatus.Manual), (step.Id, step.Status));
        Assert.Equal(UpgradeProgressState.Manual, progress[^1].State);
        var finding = Assert.Single(step.Findings);
        Assert.Equal("project.restoreFailed", finding.Code);
        Assert.Contains("Missing.Example.Package", finding.Message, StringComparison.Ordinal);
        Assert.Equal(original, app.Text(AppPaths.Project));
        Assert.False(Directory.Exists(app.PathOf("App/obj")));

        plan.Apply(token: TestContext.Current.CancellationToken);

        Assert.Contains("net11.0", app.Text(AppPaths.Project), StringComparison.Ordinal);
        Assert.Equal(OldLock, app.Text(LockPath));
        Assert.DoesNotContain(plan.Changes, change => change.Path.Value == LockPath);
        Assert.False(Directory.Exists(app.PathOf("App/obj")));
    }

    [Fact]
    public async Task AnAppThatNeedsNoChangeGivesAPlanThatChangesNothing()
    {
        using var app = new AppFolder(Settled(TestApp.MinimalV8()));

        var plan = await Plan(app, UpgradeWithoutSdkCheck());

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
    public async Task AnAppTheUpgradeDoesNotTakeIsNotMigrated()
    {
        using var app = new AppFolder(TestApp.MinimalV8());
        var reason = Finding.Failed("test.unsupported", "Not from this version.");
        var progress = new List<UpgradeProgress>();
        AppDescription? asked = null;
        var upgrade = new TestUpgrade(Names.Adds("one", Names.A))
        {
            NotTaken = source =>
            {
                asked = source;
                return reason;
            },
        };

        var plan = await Plan(app, upgrade, progress.Add);

        Assert.IsType<AppDescription.FormsApp.LibraryV8OrEarlier>(asked);
        Assert.Equal((UpgradeOutcome.Unsupported, reason), (plan.Outcome, plan.Problem));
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
        var appends = Names.Appends();
        var progress = new List<UpgradeProgress>();

        var plan = await Plan(app, new TestUpgrade(appends), progress.Add);

        Assert.Equal(UpgradeOutcome.Failed, plan.Outcome);
        Assert.Equal("upgrade.notStable", plan.Problem?.Code);
        Assert.Contains("'The appends' changes a.json", plan.Problem?.Message, StringComparison.Ordinal);
        Assert.False(plan.CanApply);
        Assert.Equal(("upgrade.verify", UpgradeProgressState.Failed), (progress[^1].Id, progress[^1].State));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUpgradeWhoseMigrationFailsOnSecondRunFailsAndKeepsFirstRunSteps(bool throws)
    {
        using var app = new AppFolder(Names.App("a.json"));
        var check = new TestMigration(
            "check",
            migration =>
            {
                var read = migration.Reads(Names.A);
                migration.Runs(run =>
                {
                    var file = run.Read(read) ?? throw new InvalidOperationException("No file.");
                    if (!Names.In(file.Document).Contains("bad"))
                        return;
                    if (throws)
                        throw new InvalidOperationException("specific error");
                    run.Report(Finding.Failed("check.invalid", "bad entry"));
                });
            }
        );
        var progress = new List<UpgradeProgress>();

        var plan = await Plan(app, new TestUpgrade(check, Names.Adds("bad", Names.A)), progress.Add);

        Assert.Equal(UpgradeOutcome.Failed, plan.Outcome);
        Assert.False(plan.CanApply);
        Assert.Equal(["check", "bad"], plan.Steps.Select(step => step.Id));
        Assert.Equal("upgrade.notStable", plan.Problem?.Code);
        Assert.Contains(
            "'The check' failed when run on its own result",
            plan.Problem?.Message,
            StringComparison.Ordinal
        );
        Assert.Contains(throws ? "specific error" : "bad entry", plan.Problem?.Message, StringComparison.Ordinal);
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

    [Fact]
    public async Task CancellingWaitsForStartedDerivationsBeforeRemovingTheToolFolder()
    {
        var testToken = TestContext.Current.CancellationToken;
        using var app = new AppFolder(Names.App("a.json"));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(testToken);
        var entered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var value = Derived.ByTools<string>(
            "slow",
            "tool",
            async (_, folder) =>
            {
                entered.SetResult(folder.Path);
                await release.Task.WaitAsync(testToken);
                finished.SetResult();
                return "done";
            }
        );
        using var barrier = new Barrier(2, _ => running.TrySetResult());
        TestMigration Cancels(string id) =>
            new(
                id,
                migration =>
                    migration.Runs(run =>
                    {
                        if (!barrier.SignalAndWait(TimeSpan.FromSeconds(10), run.Token))
                            throw new TimeoutException("The other migration did not start.");
                        run.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
                        run.Token.ThrowIfCancellationRequested();
                    })
            );
        var later = new TestMigration(
            "later",
            migration =>
            {
                migration.Requires("one");
                migration.Needs(value);
                migration.Runs(_ => { });
            }
        );

        var planning = new UpgradeEngine().Plan(
            new UpgradeRequest(app.Root, new TestUpgrade(Cancels("one"), Cancels("two"), later)),
            token: cancel.Token
        );
        var path = await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), testToken);
        await running.Task.WaitAsync(TimeSpan.FromSeconds(10), testToken);
        await cancel.CancelAsync();

        try
        {
            var first = await Task.WhenAny(planning, Task.Delay(300, testToken));
            Assert.NotSame(planning, first);
            Assert.False(finished.Task.IsCompleted);
            Assert.True(Directory.Exists(path));
        }
        finally
        {
            release.TrySetResult();
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(10), testToken);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => planning);
        }

        Assert.False(Directory.Exists(path));
    }
}
