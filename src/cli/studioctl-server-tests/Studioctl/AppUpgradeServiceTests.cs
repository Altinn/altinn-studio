using System.Xml.Linq;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.StudioctlServer.Studioctl;
using LibGit2Sharp;
using NuGet.Versioning;
using Studioctl.Tests.UpgradeV2;
using TestAppFolder = Studioctl.Tests.UpgradeV2.AppFolder;

namespace Studioctl.Tests.Studioctl;

public sealed class AppUpgradeServiceTests
{
    private static Task<DotnetSdk> CompatibleSdk(string _, NuGetVersion minimum, CancellationToken __) =>
        Task.FromResult<DotnetSdk>(new DotnetSdk.Compatible(minimum));

    private static TestApp OfflineSourceApp() =>
        TestApp
            .MinimalV8()
            .WithFile(
                AppPaths.Project,
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup><ProjectReference Include="../Library/Altinn.App.Api.csproj"/></ItemGroup>
                </Project>
                """
            )
            .WithFile(
                "Library/Altinn.App.Api.csproj",
                """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>"""
            )
            .WithFile("Library/Features.cs", "namespace Altinn.App.Core.Features { public sealed class Feature { } }")
            .WithFile("NuGet.Config", "<configuration><packageSources><clear/></packageSources></configuration>");

    private static void CommitEverything(TestAppFolder app)
    {
        Repository.Init(app.Root);
        using var repository = new Repository(app.Root);
        Commands.Stage(repository, "*");
        var author = new Signature("studioctl tests", "tests@example.com", DateTimeOffset.UnixEpoch);
        repository.Commit("fixture", author, author);
    }

    private static Dictionary<string, byte[]> SnapshotFiles(string root) =>
        Directory
            .EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}"))
            .ToDictionary(file => file, File.ReadAllBytes);

    [Fact]
    public async Task FrontendV4StagesTheMoveAndRepeatsWithoutChangesOrWarnings()
    {
        using var app = new TestAppFolder(Frontend3To4UpgradeTests.Source());
        CommitEverything(app);
        using var service = new AppUpgradeService();
        var request = new AppUpgradeRequest(UpgradeKinds.FrontendV4, app.Root, null, false, false);
        var result = await service.RunAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(4, AppFrontendVersionReader.Read(app.Text(AppPaths.Index))?.Major);
        Assert.False(File.Exists(app.PathOf("App/ui/layouts/Page.json")));
        Assert.True(File.Exists(app.PathOf("App/ui/form/layouts/Page.json")));
        using var repo = new Repository(app.Root);
        AssertStaged(
            repo,
            result,
            [
                AppPaths.Index,
                AppPaths.Metadata,
                AppPaths.LayoutSets,
                AppPaths.Footer,
                "App/config/texts/resource.nb.json",
                "App/ui/form/Settings.json",
                "App/ui/layouts/Page.json",
                "App/ui/form/layouts/Page.json",
            ]
        );
        var author = new Signature("studioctl tests", "tests@example.com", DateTimeOffset.UnixEpoch);
        repo.Commit("frontend v4", author, author);

        var repeat = await service.RunAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(0, repeat.ExitCode);
        Assert.Empty(repeat.Changes);
        Assert.DoesNotContain(repeat.Findings, f => f.Kind == FindingKind.Warning);
        Assert.False(repo.RetrieveStatus().IsDirty);
    }

    [Fact]
    public async Task BackendV8StagesProjectDockerfileProcessAndSettings()
    {
        using var app = new TestAppFolder(V7ToV8UpgradeTests.Source());
        CommitEverything(app);
        using var service = new AppUpgradeService();
        var request = new AppUpgradeRequest(UpgradeKinds.BackendV8, app.Root, null, false, false);
        var result = await service.RunAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("8.7.0", app.Text(AppPaths.Project));
        Assert.Contains("net8.0", app.Text(AppPaths.Project));
        Assert.Contains("8.0-alpine", app.Text(AppPaths.Dockerfile));
        Assert.Contains("altinn:taskType", app.Text(AppPaths.Process));
        Assert.Contains("RequiredValidation", app.Text("App/appsettings.json"));
        using var repo = new Repository(app.Root);
        AssertStaged(repo, result, [AppPaths.Project, AppPaths.Dockerfile, AppPaths.Process, "App/appsettings.json"]);
    }

    private static void AssertStaged(Repository repo, AppUpgradeResult result, string[] paths)
    {
        Assert.NotEmpty(result.Steps);
        Assert.All(result.Changes, change => Assert.NotEmpty(change.Owners));
        Assert.NotNull(result.StagedPaths);
        Assert.Equal(paths.Order(), result.StagedPaths.Order());
        var status = repo.RetrieveStatus(new StatusOptions { DetectRenamesInIndex = false });
        Assert.Equal(paths.Order(), status.Select(entry => entry.FilePath).Order());
        Assert.All(
            status,
            entry =>
                Assert.True(
                    entry.State is FileStatus.NewInIndex or FileStatus.ModifiedInIndex or FileStatus.DeletedFromIndex
                )
        );
    }

    [Fact]
    public async Task PlanAndApplyAgreeAndStageOnlyTheProposedChanges()
    {
        using var app = new TestAppFolder(OfflineSourceApp().WithFile("Sibling.txt", "before"));
        CommitEverything(app);
        var token = TestContext.Current.CancellationToken;
        var request = new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, false);
        using var service = new AppUpgradeService(CompatibleSdk);
        var index = Path.Combine(app.Root, ".git", "index");
        var originalIndex = await File.ReadAllBytesAsync(index, token);

        var proposed = await new UpgradeEngine().Plan(
            new UpgradeRequest(app.Root, new V8ToV9Upgrade(CompatibleSdk)),
            token: token
        );
        Assert.True(proposed.CanApply);
        Assert.NotEmpty(proposed.Changes);
        Assert.Equal(originalIndex, await File.ReadAllBytesAsync(index, token));
        Assert.False(Directory.Exists(Path.Combine(app.Root, "App", "obj")));
        Assert.Contains("net10.0", app.Text(AppPaths.Project), StringComparison.Ordinal);

        var events = new List<AppUpgradeProgress>();
        void Observe(AppUpgradeProgress activity)
        {
            events.Add(activity);
            if (activity is { Id: "workspace.apply", State: AppUpgradeProgressState.Started })
                app.Write("Sibling.txt", "concurrent");
        }

        var result = await service.RunAsync(request, token, Observe);
        Assert.True(result.IsValid);
        Assert.Equal(proposed.Outcome, result.Outcome);
        Assert.Equal("service.wait", events[0].Id);
        Assert.Equal("git.staging", events[^1].Id);
        Assert.Equal(AppUpgradeProgressState.Completed, events[^1].State);
        foreach (var group in events.Select((ev, idx) => (Event: ev, Index: idx)).GroupBy(item => item.Event.Id))
        {
            var terminal = Assert.Single(group, item => item.Event.State != AppUpgradeProgressState.Started);
            if (group.Count() == 1)
                Assert.True(terminal.Event.State is AppUpgradeProgressState.Skipped or AppUpgradeProgressState.Blocked);
            else
                Assert.True(
                    Assert.Single(group, item => item.Event.State == AppUpgradeProgressState.Started).Index
                        < terminal.Index
                );
        }

        var finished = events.Where(e => e.State != AppUpgradeProgressState.Started).ToList();
        Assert.Equal(finished, result.Events);
        var startedIds = events
            .Where(e => e.State == AppUpgradeProgressState.Started)
            .Select(e => e.Id)
            .ToHashSet(StringComparer.Ordinal);
        var eventSteps = result.Events.Select(ev => ev.Step).OfType<UpgradeStep>().ToArray();
        Assert.All(eventSteps, step => Assert.Contains(step.Id, startedIds));
        Assert.Equivalent(
            result.Steps.Select(step => step.Id).Append("git.staging"),
            eventSteps.Select(step => step.Id)
        );
        Assert.Equal(proposed.Steps.Select(step => step.Id), result.Steps.Select(step => step.Id));

        var stagingStep = Assert.IsType<UpgradeStep>(result.StagingStep);
        var staged = Assert.Single(stagingStep.Findings);
        Assert.Equal("git.staged", staged.Code);
        var stagedPaths = Assert.IsAssignableFrom<IReadOnlySet<string>>(result.StagedPaths);
        Assert.Equivalent(proposed.Changes.Select(c => c.Path.Value), result.Changes.Select(c => c.Path));
        Assert.All(result.Changes, change => Assert.Contains(change.Path, stagedPaths));
        using var repo = new Repository(app.Root);
        Assert.Equal(FileStatus.ModifiedInWorkdir, repo.RetrieveStatus("Sibling.txt"));
        Assert.Equal(FileStatus.ModifiedInIndex, repo.RetrieveStatus("App/App.csproj"));
    }

    [Fact]
    public async Task PublicationFailureIdentifiesTheFailurePhase()
    {
        using var app = new TestAppFolder(OfflineSourceApp());
        CommitEverything(app);
        var projectFile = app.PathOf(AppPaths.Project);
        var request = new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, false);
        var events = new List<AppUpgradeProgress>();
        void Observe(AppUpgradeProgress activity)
        {
            events.Add(activity);
            if (activity is { Id: "workspace.apply", State: AppUpgradeProgressState.Started })
                File.SetAttributes(projectFile, File.GetAttributes(projectFile) | FileAttributes.ReadOnly);
        }

        using var service = new AppUpgradeService(CompatibleSdk);
        try
        {
            var result = await service.RunAsync(request, TestContext.Current.CancellationToken, Observe);

            Assert.Equal(1, result.ExitCode);
            Assert.Equal(UpgradeOutcome.Failed, result.Outcome);
            Assert.Equal("checkout.publicationFailed", result.Problem?.Code);
            Assert.Equal("workspace.apply", events[^1].Id);
            Assert.Equal(AppUpgradeProgressState.Failed, events[^1].State);
            Assert.NotEmpty(result.Changes);
            Assert.Null(result.StagingStep);
            Assert.Empty(Assert.IsAssignableFrom<IReadOnlySet<string>>(result.StagedPaths));
            Assert.Contains("net10.0", app.Text(AppPaths.Project), StringComparison.Ordinal);
            Assert.Contains("App.csproj", result.Error, StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(projectFile))
                File.SetAttributes(projectFile, FileAttributes.Normal);
        }
    }

    [Fact]
    public async Task IgnoredTaskPageCannotLeaveOnlyTheSourceDeletionInGit()
    {
        const string source = "App/ui/form/layouts/Page.json";
        const string destination = "App/ui/Task_1/layouts/Page.json";
        using var app = new TestAppFolder(
            OfflineSourceApp()
                .WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"model","taskId":"Task_1"}]}""")
                .WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"form","tasks":["Task_1"],"dataType":"model"}]}""")
                .WithFile(source, """{"data":{"layout":[]}}""")
                .WithFile(".gitignore", destination + "\n")
        );
        CommitEverything(app);

        var request = new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, false);
        using var service = new AppUpgradeService(CompatibleSdk);
        var result = await service.RunAsync(request, TestContext.Current.CancellationToken);

        Assert.Contains(result.Changes, c => c.Path == source && c.Operation == FileOperation.Delete);
        Assert.Contains(result.Changes, c => c.Path == destination && c.Operation == FileOperation.Create);
        using var repo = new Repository(app.Root);
        using var staged = repo.Diff.Compare<TreeChanges>(repo.Head.Tip.Tree, DiffTargets.Index);
        Assert.Empty(staged);
        Assert.False(repo.RetrieveStatus().IsDirty);
        Assert.False(File.Exists(app.PathOf(destination)));
        Assert.True(File.Exists(app.PathOf(source)));
        Assert.Equal(1, result.ExitCode);
        var problem = Assert.IsType<Finding>(result.Problem);
        Assert.Equal("git.ignoredDestination", problem.Code);
        Assert.Equal(AppPath.Parse(destination), Assert.Single(problem.Evidence).Path);
        Assert.Equal(
            AppUpgradeProgressState.Blocked,
            Assert.Single(result.Events, e => e.Id == "workspace.apply").State
        );
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlySet<string>>(result.StagedPaths));
    }

    [Fact]
    public async Task CancellationBeforePublicationLeavesTheWorkingCopyAndIndexAlone()
    {
        using var app = new TestAppFolder(OfflineSourceApp());
        CommitEverything(app);
        var request = new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var events = new List<AppUpgradeProgress>();
        void Observe(AppUpgradeProgress activity)
        {
            events.Add(activity);
            if (activity is { Id: "upgrade.verify", State: AppUpgradeProgressState.Started })
                cancellation.Cancel();
        }

        using var service = new AppUpgradeService(CompatibleSdk);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.RunAsync(request, cancellation.Token, Observe)
        );
        Assert.True(cancellation.IsCancellationRequested);
        Assert.Contains(events, e => e is { Id: "upgrade.verify", State: AppUpgradeProgressState.Started });
        Assert.DoesNotContain(events, e => e.Id == "workspace.apply");
        using var repo = new Repository(app.Root);
        Assert.False(repo.RetrieveStatus().IsDirty);
        Assert.False(Directory.Exists(Path.Combine(app.Root, "App", "obj")));
    }

    [Fact]
    public async Task UnavailableTargetLeavesAllApplicationFilesIntact()
    {
        using var app = new TestAppFolder(
            TestApp
                .Empty()
                .WithFile("NuGet.Config", "<configuration><packageSources><clear/></packageSources></configuration>")
                .WithFile(
                    AppPaths.Project,
                    """
                    <Project Sdk="Microsoft.NET.Sdk.Web">
                      <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                      <ItemGroup>
                        <PackageReference Include="Altinn.App.Api" Version="8.8.0" />
                        <PackageReference Include="Swashbuckle.AspNetCore" Version="6.5.0" />
                      </ItemGroup>
                    </Project>
                    """
                )
                .WithFile("App/ui/form/layouts/Page.json", """{"data":{"layout":[{"id":"a","type":"Header"}]}}""")
        );
        CommitEverything(app);

        using var service = new AppUpgradeService(CompatibleSdk);
        var result = await service.RunAsync(
            new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, false),
            TestContext.Current.CancellationToken
        );

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(UpgradeOutcome.Failed, result.Outcome);
        Assert.Empty(result.Changes);
        using var repo = new Repository(app.Root);
        Assert.False(repo.RetrieveStatus().IsDirty);
    }

    [Fact]
    public async Task DirtyCheckoutIsRefusedWithStableCode()
    {
        using var app = new TestAppFolder(OfflineSourceApp());
        CommitEverything(app);
        app.Write(AppPaths.Program, "private work");

        using var service = new AppUpgradeService(CompatibleSdk);
        var request = new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, false);
        var result = await service.RunAsync(request, TestContext.Current.CancellationToken);

        Assert.False(result.IsValid);
        Assert.Equal(UpgradeOutcome.Refused, result.Outcome);
        Assert.Equal("checkout.dirty", result.Problem?.Code);
        Assert.Empty(result.Changes);
        Assert.Empty(result.Findings);
        Assert.Equal("private work", app.Text(AppPaths.Program));
    }

    [Fact]
    public async Task ApplyRecordsMetadataLocationAndPreservesCommentAndBinding()
    {
        var source = TaskBindingApps.Commented.ReadText(AppPaths.Metadata);
        using var app = new TestAppFolder(OfflineSourceApp().WithFile(AppPaths.Metadata, source));
        CommitEverything(app);

        var request = new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, false);
        using var service = new AppUpgradeService(CompatibleSdk);
        var applied = await service.RunAsync(request, TestContext.Current.CancellationToken);

        var step = Assert.Single(applied.Steps, s => s.Id == "app.dataTypeTaskIds");
        var finding = Assert.Single(step.Findings, f => f.Code == "metadata.convertTaskId");
        Assert.Equal(FindingKind.Changed, finding.Kind);
        var location = Assert.Single(finding.Evidence);
        Assert.Equal(AppPath.Parse(AppPaths.Metadata), location.Path);
        Assert.Equal("model", location.Symbol);

        var change = Assert.Single(applied.Changes, c => c.Path == AppPaths.Metadata);
        var stagedPaths = Assert.IsAssignableFrom<IReadOnlySet<string>>(applied.StagedPaths);
        Assert.Contains(AppPaths.Metadata, stagedPaths);
        Assert.Contains("app.dataTypeTaskIds", change.Owners);
        Assert.Equal("""{/* c */"dataTypes":[{"id":"model","taskIds":["Task_1"]}]}""", app.Text(AppPaths.Metadata));
        Assert.DoesNotContain(step.Findings, f => f.Kind == FindingKind.Manual);
    }

    [Fact]
    public async Task GlobalJsonPinningMissingSdkRefusesBeforeChangingTheApp()
    {
        using var app = new TestAppFolder(
            TestApp
                .MinimalV8()
                .WithFile("global.json", """{ "sdk": { "version": "999.0.100", "rollForward": "disable" } }""")
        );
        var before = SnapshotFiles(app.Root);

        using var service = new AppUpgradeService();
        var result = await service.RunAsync(
            new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, AllowDirty: true),
            TestContext.Current.CancellationToken
        );

        Assert.False(result.IsValid);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(UpgradeOutcome.Refused, result.Outcome);
        Assert.Empty(result.Output);
        Assert.Empty(result.Error);
        Assert.Empty(Endpoints.ProjectSteps(result));
        Assert.Contains(Path.GetFullPath(app.PathOf("global.json")), result.Message, StringComparison.Ordinal);
        Assert.Contains("999.0.100", result.Message, StringComparison.Ordinal);
        var after = SnapshotFiles(app.Root);
        Assert.Equal(before.Keys.Order(), after.Keys.Order());
        Assert.All(before, file => Assert.Equal(file.Value, after[file.Key]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SdkRequirementFailsInRootOrAppFolderRefusesBeforeChangingTheApp(bool appSdkFails)
    {
        using var app = new TestAppFolder(TestApp.MinimalV8());
        var appProjectFolder = Path.Combine(app.Root, AppPaths.App);
        var calls = new List<(string Directory, NuGetVersion MinimumVersion, CancellationToken Token)>();
        var before = SnapshotFiles(app.Root);

        using var service = new AppUpgradeService(
            (directory, minimum, token) =>
            {
                calls.Add((directory, minimum, token));
                return Task.FromResult<DotnetSdk>(
                    appSdkFails && directory == app.Root
                        ? new DotnetSdk.Compatible(minimum)
                        : new DotnetSdk.StartFailed("SDK requirement failed.")
                );
            }
        );

        var result = await service.RunAsync(
            new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, AllowDirty: true),
            TestContext.Current.CancellationToken
        );

        Assert.False(result.IsValid);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(UpgradeOutcome.Refused, result.Outcome);
        Assert.Equal("sdk.start", result.Problem?.Code);
        Assert.Contains("SDK requirement failed.", result.Message, StringComparison.Ordinal);
        Assert.Empty(Endpoints.ProjectSteps(result));
        var expectedDirectories = appSdkFails ? new[] { app.Root, appProjectFolder } : new[] { app.Root };
        Assert.Equal(expectedDirectories, calls.Select(call => call.Directory));
        Assert.All(
            calls,
            call =>
            {
                Assert.Equal(V8ToV9Upgrade.MinimumSdk, call.MinimumVersion);
                Assert.Equal(TestContext.Current.CancellationToken, call.Token);
            }
        );
        var after = SnapshotFiles(app.Root);
        Assert.Equal(before.Keys.Order(), after.Keys.Order());
        Assert.All(before, file => Assert.Equal(file.Value, after[file.Key]));
    }

    [Fact]
    public async Task AllowDirtyRunsOnDirtyTreeAndLeavesChangesUnstaged()
    {
        using var app = new TestAppFolder(Names.App("a.json").WithFile("Sibling.txt", "before"));
        CommitEverything(app);
        app.Write("Sibling.txt", "local change");

        using var service = new AppUpgradeService(_ => new TestUpgrade(Names.Adds("one", Names.A)));
        var result = await service.RunAsync(
            new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, AllowDirty: true),
            TestContext.Current.CancellationToken
        );

        Assert.True(result.IsValid);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            AppUpgradeProgressState.Skipped,
            Assert.Single(result.Events, e => e.Id == "checkout.check").State
        );
        Assert.Equal(AppUpgradeProgressState.Skipped, Assert.Single(result.Events, e => e.Id == "git.staging").State);
        Assert.Null(result.StagingStep);
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlySet<string>>(result.StagedPaths));
        Assert.Contains("""["one"]""", app.Text("a.json"), StringComparison.Ordinal);
        using var repo = new Repository(app.Root);
        Assert.Equal(FileStatus.ModifiedInWorkdir, repo.RetrieveStatus("a.json"));
        Assert.Equal(FileStatus.ModifiedInWorkdir, repo.RetrieveStatus("Sibling.txt"));
    }

    [Fact]
    public async Task NonGitFolderAppliesChangesAndSkipsStaging()
    {
        using var app = new TestAppFolder(Names.App("a.json"));
        using var service = new AppUpgradeService(_ => new TestUpgrade(Names.Adds("one", Names.A)));

        var result = await service.RunAsync(
            new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, AllowDirty: false),
            TestContext.Current.CancellationToken
        );

        Assert.True(result.IsValid);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("""["one"]""", app.Text("a.json"), StringComparison.Ordinal);
        var stagingStep = Assert.IsType<UpgradeStep>(result.StagingStep);
        var finding = Assert.Single(stagingStep.Findings);
        Assert.Equal("git.noRepository", finding.Code);
        Assert.Equal(FindingKind.Unchanged, finding.Kind);
        Assert.Equal(AppUpgradeProgressState.Skipped, Assert.Single(result.Events, e => e.Id == "git.staging").State);
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlySet<string>>(result.StagedPaths));
        var projectedStaging = Assert.Single(Endpoints.ProjectSteps(result), s => s.Name == "Staging changes");
        Assert.Equal("SKIP", Assert.Single(projectedStaging.Messages).Status);
    }

    [Fact]
    public async Task ConcurrentRequestsAreSerializedByTheUpgradeLock()
    {
        using var app = new TestAppFolder(Names.App("a.json"));
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = 0;
        var overlapped = false;
        var callCount = 0;

        using var service = new AppUpgradeService(_ => new BlockingUpgrade(async token =>
        {
            if (Interlocked.Increment(ref active) > 1)
                overlapped = true;
            try
            {
                if (Interlocked.Increment(ref callCount) == 1)
                {
                    firstEntered.TrySetResult();
                    await releaseFirst.Task.WaitAsync(token);
                }
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        }));
        var request = new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, AllowDirty: true);
        var token = TestContext.Current.CancellationToken;

        var first = service.RunAsync(request, token);
        await firstEntered.Task.WaitAsync(token);

        var secondStartedWaiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = service.RunAsync(
            request,
            token,
            ev =>
            {
                if (ev is { Id: "service.wait", State: AppUpgradeProgressState.Started })
                    secondStartedWaiting.TrySetResult();
            }
        );
        await secondStartedWaiting.Task.WaitAsync(token);
        Assert.False(second.IsCompleted);
        Assert.Equal(1, Volatile.Read(ref callCount));

        releaseFirst.SetResult();
        var results = await Task.WhenAll(first, second);

        Assert.False(overlapped);
        Assert.Equal(2, callCount);
        Assert.All(results, r => Assert.Equal(0, r.ExitCode));
    }

    [Fact]
    public async Task StudioProjectModePlumbsConvertPackageReferencesAndStudioRoot()
    {
        using var app = new TestAppFolder(
            TestApp
                .Empty()
                .WithFile(
                    AppPaths.Project,
                    """
                    <Project Sdk="Microsoft.NET.Sdk.Web">
                      <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                      <ItemGroup>
                        <PackageReference Include="Altinn.App.Api" Version="8.8.0" />
                        <PackageReference Include="Altinn.App.Core" Version="8.8.0" />
                      </ItemGroup>
                    </Project>
                    """
                )
                .WithFile(
                    "src/App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj",
                    """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>"""
                )
                .WithFile(
                    "src/App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj",
                    """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>"""
                )
                .WithFile("NuGet.Config", "<configuration><packageSources><clear/></packageSources></configuration>")
        );

        using var service = new AppUpgradeService(CompatibleSdk);
        var result = await service.RunAsync(
            new AppUpgradeRequest(
                UpgradeKinds.V9,
                app.Root,
                StudioRoot: app.Root,
                ConvertPackageReferences: true,
                AllowDirty: true
            ),
            TestContext.Current.CancellationToken
        );

        Assert.Equal(0, result.ExitCode);
        var project = XDocument.Load(app.PathOf(AppPaths.Project));
        Assert.Equal("net11.0", project.Descendants("TargetFramework").Single().Value);
        Assert.Empty(project.Descendants("PackageReference"));
        Assert.Equal(2, project.Descendants("ProjectReference").Count());
    }

    [Fact]
    public async Task MissingAppProjectReportsCheckoutMissingProjectStepAfterSdkCheck()
    {
        using var app = new TestAppFolder(TestApp.Empty());
        var probedFolders = new List<string>();
        using var service = new AppUpgradeService(
            (folder, minimum, _) =>
            {
                probedFolders.Add(folder);
                return Task.FromResult<DotnetSdk>(new DotnetSdk.Compatible(minimum));
            }
        );

        var result = await service.RunAsync(
            new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, AllowDirty: true),
            TestContext.Current.CancellationToken
        );

        Assert.Equal([app.Root], probedFolders);
        Assert.True(result.IsValid);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(UpgradeOutcome.Failed, result.Outcome);
        var projectStep = Assert.Single(result.Steps, s => s.Id == "project.framework");
        var finding = Assert.Single(projectStep.Findings, f => f.Code == "checkout.missingProject");
        Assert.Equal(FindingKind.Failed, finding.Kind);
        Assert.Empty(result.Changes);
    }

    [Fact]
    public async Task UnsupportedSourceAndUneditableVersionReturnExitCodeTwoWithoutTouchingFiles()
    {
        using var unsupportedApp = new TestAppFolder(
            TestApp
                .Empty()
                .WithFile("NuGet.Config", "<configuration><packageSources><clear/></packageSources></configuration>")
                .WithFile(
                    AppPaths.Project,
                    """
                    <Project Sdk="Microsoft.NET.Sdk.Web">
                      <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
                      <ItemGroup><PackageReference Include="Altinn.App.Api" Version="7.5.0" /></ItemGroup>
                    </Project>
                    """
                )
                .WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"model","taskId":"Task_1"}]}""")
        );
        CommitEverything(unsupportedApp);
        var unsupportedBefore = SnapshotFiles(unsupportedApp.Root);
        using var service = new AppUpgradeService(CompatibleSdk);

        var unsupported = await service.RunAsync(
            new AppUpgradeRequest(UpgradeKinds.V9, unsupportedApp.Root, null, false, AllowDirty: false),
            TestContext.Current.CancellationToken
        );
        Assert.True(unsupported.IsValid);
        Assert.Equal(2, unsupported.ExitCode);
        Assert.Equal(UpgradeOutcome.Unsupported, unsupported.Outcome);
        Assert.Equal("upgrade failed", unsupported.Message);
        Assert.Empty(unsupported.Output);
        var unsupportedProblem = Assert.IsType<Finding>(unsupported.Problem);
        Assert.Equal(
            (FindingKind.Failed, "project.unsupportedSource"),
            (unsupportedProblem.Kind, unsupportedProblem.Code)
        );
        Assert.Equal(unsupportedProblem.Message + Environment.NewLine, unsupported.Error);
        Assert.Empty(unsupported.Steps);
        Assert.Empty(unsupported.Findings);
        Assert.Empty(unsupported.Changes);
        Assert.Null(unsupported.StagingStep);
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlySet<string>>(unsupported.StagedPaths));
        AssertFilesUnchanged(unsupportedApp.Root, unsupportedBefore);
        using (var repo = new Repository(unsupportedApp.Root))
            Assert.False(repo.RetrieveStatus().IsDirty);

        using var centralApp = new TestAppFolder(
            TestApp
                .Empty()
                .WithFile("NuGet.Config", "<configuration><packageSources><clear/></packageSources></configuration>")
                .WithFile(
                    AppPaths.PackagesPropsName,
                    """
                    <Project>
                      <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
                      <ItemGroup><PackageVersion Include="Altinn.App.Api" Version="8.11.3" /></ItemGroup>
                    </Project>
                    """
                )
                .WithFile(
                    AppPaths.Project,
                    """
                    <Project Sdk="Microsoft.NET.Sdk.Web">
                      <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
                      <ItemGroup><PackageReference Include="Altinn.App.Api" /></ItemGroup>
                    </Project>
                    """
                )
                .WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"model","taskId":"Task_1"}]}""")
        );
        CommitEverything(centralApp);
        var centralBefore = SnapshotFiles(centralApp.Root);

        var central = await service.RunAsync(
            new AppUpgradeRequest(UpgradeKinds.V9, centralApp.Root, null, false, AllowDirty: false),
            TestContext.Current.CancellationToken
        );
        Assert.True(central.IsValid);
        Assert.Equal(2, central.ExitCode);
        Assert.Equal(UpgradeOutcome.Unsupported, central.Outcome);
        Assert.Equal("upgrade failed", central.Message);
        Assert.Empty(central.Output);
        var centralProblem = Assert.IsType<Finding>(central.Problem);
        Assert.Equal((FindingKind.Manual, "project.uneditableVersion"), (centralProblem.Kind, centralProblem.Code));
        Assert.Equal(centralProblem.Message + Environment.NewLine, central.Error);
        Assert.Empty(central.Steps);
        Assert.Empty(central.Findings);
        Assert.Empty(central.Changes);
        Assert.Null(central.StagingStep);
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlySet<string>>(central.StagedPaths));
        AssertFilesUnchanged(centralApp.Root, centralBefore);
        using (var repo = new Repository(centralApp.Root))
            Assert.False(repo.RetrieveStatus().IsDirty);

        static void AssertFilesUnchanged(string root, Dictionary<string, byte[]> before)
        {
            var after = SnapshotFiles(root);
            Assert.Equal(before.Keys.Order(), after.Keys.Order());
            Assert.All(before, file => Assert.Equal(file.Value, after[file.Key]));
        }
    }

    [Fact]
    public async Task CancellationDuringApplyMarksApplyStageCancelled()
    {
        using var app = new TestAppFolder(Names.App("a.json"));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var events = new List<AppUpgradeProgress>();
        void Observe(AppUpgradeProgress activity)
        {
            events.Add(activity);
            if (activity is { Id: "workspace.apply", State: AppUpgradeProgressState.Started })
                cancellation.Cancel();
        }

        using var service = new AppUpgradeService(_ => new TestUpgrade(Names.Adds("one", Names.A)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.RunAsync(
                new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, AllowDirty: true),
                cancellation.Token,
                Observe
            )
        );

        Assert.Equal(("workspace.apply", AppUpgradeProgressState.Cancelled), (events[^1].Id, events[^1].State));
        Assert.Equal(Names.None, app.Text("a.json"));
    }

    private sealed class BlockingUpgrade(Func<CancellationToken, Task> onPreflight) : IUpgrade
    {
        public async Task<Finding?> Preflight(string appFolder, CancellationToken token)
        {
            await onPreflight(token);
            return null;
        }

        public Finding? Unsupported(AppDescription source) => null;

        public IReadOnlyList<IMigration> Migrations(AppDescription source) => [];

        public Finding? Verify(AppDescription before, AppDescription after) => null;
    }
}
