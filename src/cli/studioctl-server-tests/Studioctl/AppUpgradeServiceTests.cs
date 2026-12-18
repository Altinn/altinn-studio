using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.StudioctlServer.Studioctl;
using LibGit2Sharp;
using Studioctl.Tests.Upgrade;
using static Studioctl.Tests.Studioctl.UpgradeCheckout;
using TestAppFolder = Studioctl.Tests.Upgrade.AppFolder;

namespace Studioctl.Tests.Studioctl;

public sealed class AppUpgradeServiceTests
{
    private static Dictionary<string, byte[]> SnapshotFiles(string root) =>
        Directory
            .EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}"))
            .ToDictionary(file => file, File.ReadAllBytes);

    [Theory]
    [InlineData("7.2.0", 3, UpgradeKinds.BackendV8)]
    [InlineData("8.11.3", 3, UpgradeKinds.FrontendV4)]
    [InlineData("8.*", 4, UpgradeKinds.V9)]
    [InlineData("8.11.3", null, UpgradeKinds.V9)]
    [InlineData("9.0.0", null, UpgradeKinds.V9)]
    [InlineData("9.0.0-preview.18", 4, UpgradeKinds.V9)]
    [InlineData(null, 3, UpgradeKinds.FrontendV4)]
    [InlineData(null, 4, null)]
    [InlineData("[8.0,10.0)", 4, null)]
    [InlineData("10.0.0", null, null)]
    public void InfersOneUpgradeFromTheAppLibraryAndFrontend(string? library, int? frontend, string? expected)
    {
        var app = V7App.Project(V7App.Reference("Altinn.App.Api", library));
        if (frontend is not null)
            app = app.WithFile(
                AppPaths.Index,
                $"""<script src="https://altinncdn.no/toolkits/altinn-app-frontend/{frontend}/altinn-app-frontend.js"></script>"""
            );

        Assert.Equal(expected, UpgradeKinds.Infer(UpgradeRun.Snapshot(app).Description));
    }

    [Fact]
    public async Task UnknownVersionWithoutAKindLeavesTheAppUntouched()
    {
        using var app = new TestAppFolder(V7App.Project(V7App.Reference("Altinn.App.Api", "$(Missing)")));
        var before = SnapshotFiles(app.Root);
        using var service = new AppUpgradeService();
        var result = await service.RunAsync(
            new AppUpgradeRequest(null, app.Root, null, false, AllowDirty: true),
            TestContext.Current.CancellationToken
        );

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("frontend-v4, backend-v8 or v9", result.Error, StringComparison.Ordinal);
        Assert.Empty(result.Steps);
        AssertFilesUnchanged(app.Root, before);
    }

    [Fact]
    public async Task FrontendV4StagesTheMoveAndRepeatsWithoutChangesOrWarnings()
    {
        using var app = new TestAppFolder(
            Frontend3App
                .Source()
                .WithFile(
                    AppPaths.Index,
                    """<script src="https://altinncdn.no/toolkits/altinn-app-frontend/3/altinn-app-frontend.js"></script>"""
                )
        );
        CommitEverything(app);
        using var service = new AppUpgradeService();
        var request = new AppUpgradeRequest(UpgradeKinds.FrontendV4, app.Root, null, false, false, IncludeReport: true);
        var result = await service.RunAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        var report = Assert.IsType<AppUpgradeReport>(result.Report);
        Assert.True(report.Staged);
        Assert.All(report.Changes, change => Assert.True(change.Applied));
        Assert.Equal("3", report.SourceVersion);
        Assert.Equal("4", report.TargetVersion);
        Assert.Contains(report.Changes, change => change.Path == Frontend3App.Page && change.Operation == "Delete");
        Assert.Contains(
            report.Changes,
            change => change.Path == "App/ui/form/layouts/Page.json" && change.Operation == "Create"
        );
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
        Assert.False(Assert.IsType<AppUpgradeReport>(repeat.Report).Staged);
        Assert.All(repeat.Steps, step => Assert.Empty(step.ChangedFiles));
        Assert.DoesNotContain(repeat.Steps.SelectMany(step => step.Findings), f => f.Kind == FindingKind.Warning);
        Assert.False(repo.RetrieveStatus().IsDirty);
    }

    [Fact]
    public async Task BackendV8StagesProjectDockerfileProcessAndSettings()
    {
        using var app = new TestAppFolder(V7App.Source());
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

    private static IEnumerable<string> StagedPaths(Repository repo) =>
        repo.RetrieveStatus(new StatusOptions { DetectRenamesInIndex = false })
            .Where(entry =>
                (entry.State & (FileStatus.NewInIndex | FileStatus.ModifiedInIndex | FileStatus.DeletedFromIndex)) != 0
            )
            .Select(entry => entry.FilePath)
            .Order();

    private static void AssertStaged(Repository repo, AppUpgradeResult result, string[] paths)
    {
        Assert.NotEmpty(result.Steps);
        var changed = result.Steps.SelectMany(step => step.ChangedFiles).Select(path => path.Value);
        Assert.All(paths, path => Assert.Contains(path, changed));
        Assert.Equal(paths.Order(), StagedPaths(repo));
        Assert.All(
            repo.RetrieveStatus(new StatusOptions { DetectRenamesInIndex = false }),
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

        var events = new List<UpgradeProgress>();
        void Observe(UpgradeProgress activity)
        {
            events.Add(activity);
            if (activity is { Id: "workspace.apply", State: UpgradeProgressState.Started })
                app.Write("Sibling.txt", "concurrent");
        }

        var result = await service.RunAsync(request, token, Observe);
        Assert.True(result.IsValid);
        Assert.Equal(proposed.Outcome == UpgradeOutcome.Manual ? 3 : 0, result.ExitCode);
        Assert.Equal("upgrade completed", result.Message);
        Assert.Equal("service.wait", events[0].Id);
        Assert.Equal("git.staging", events[^1].Id);
        Assert.Equal(UpgradeProgressState.Completed, events[^1].State);
        foreach (var group in events.Select((ev, idx) => (Event: ev, Index: idx)).GroupBy(item => item.Event.Id))
        {
            var terminal = Assert.Single(group, item => item.Event.State != UpgradeProgressState.Started);
            if (group.Count() == 1)
                Assert.True(terminal.Event.State is UpgradeProgressState.Skipped or UpgradeProgressState.Blocked);
            else
                Assert.True(
                    Assert.Single(group, item => item.Event.State == UpgradeProgressState.Started).Index
                        < terminal.Index
                );
        }

        var finished = events.Where(e => e.State != UpgradeProgressState.Started).ToList();
        var startedIds = events
            .Where(e => e.State == UpgradeProgressState.Started)
            .Select(e => e.Id)
            .ToHashSet(StringComparer.Ordinal);
        var eventSteps = finished.Select(ev => ev.Step).OfType<UpgradeStep>().ToArray();
        Assert.All(eventSteps, step => Assert.Contains(step.Id, startedIds));
        Assert.Equivalent(
            result.Steps.Select(step => step.Id).Append("git.staging"),
            eventSteps.Select(step => step.Id)
        );
        Assert.Equal(proposed.Steps.Select(step => step.Id), result.Steps.Select(step => step.Id));

        var stagingStep = Assert.IsType<UpgradeStep>(result.StagingStep);
        var staged = Assert.Single(stagingStep.Findings);
        Assert.Equal("git.staged", staged.Code);
        using var repo = new Repository(app.Root);
        Assert.Equal(proposed.Changes.Select(c => c.Path.Value).Order(), StagedPaths(repo));
        Assert.Equal("Sibling.txt", Assert.Single(repo.RetrieveStatus().Modified).FilePath);
        Assert.Equal(FileStatus.ModifiedInWorkdir, repo.RetrieveStatus("Sibling.txt"));
        Assert.Equal(FileStatus.ModifiedInIndex, repo.RetrieveStatus("App/App.csproj"));
    }

    [Fact]
    public async Task PublicationFailureIdentifiesTheFailurePhase()
    {
        using var app = new TestAppFolder(OfflineSourceApp());
        CommitEverything(app);
        var projectFile = app.PathOf(AppPaths.Project);
        var request = new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, false, IncludeReport: true);
        var events = new List<UpgradeProgress>();
        void Observe(UpgradeProgress activity)
        {
            events.Add(activity);
            if (activity is { Id: "workspace.apply", State: UpgradeProgressState.Started })
                File.SetAttributes(projectFile, File.GetAttributes(projectFile) | FileAttributes.ReadOnly);
        }

        using var service = new AppUpgradeService(CompatibleSdk);
        try
        {
            var result = await service.RunAsync(request, TestContext.Current.CancellationToken, Observe);

            Assert.Equal(1, result.ExitCode);
            Assert.Equal("upgrade failed", result.Message);
            Assert.Equal("checkout.publicationFailed", result.Problem?.Code);
            var report = Assert.IsType<AppUpgradeReport>(result.Report);
            Assert.False(report.Staged);
            Assert.NotEmpty(report.Changes);
            Assert.All(report.Changes, change => Assert.False(change.Applied));
            Assert.Contains(report.Findings, issue => issue.Code == "checkout.publicationFailed");
            Assert.Equal("workspace.apply", events[^1].Id);
            Assert.Equal(UpgradeProgressState.Failed, events[^1].State);
            Assert.Contains(result.Steps, step => step.ChangedFiles.Count > 0);
            Assert.Null(result.StagingStep);
            using var repo = new Repository(app.Root);
            Assert.Empty(StagedPaths(repo));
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
    public async Task ReportDistinguishesAnIgnoredLocalFileFromStagedEdits()
    {
        using var app = new TestAppFolder(Names.App("a.json", "b.json").WithFile(".gitignore", "b.json\n"));
        CommitEverything(app);
        using var service = new AppUpgradeService(_ => new TestUpgrade(
            Names.Adds("one", Names.A),
            Names.Adds("two", Names.B)
        ));
        var request = new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, false, IncludeReport: true);
        var result = await service.RunAsync(request, TestContext.Current.CancellationToken);

        var report = Assert.IsType<AppUpgradeReport>(result.Report);
        Assert.False(report.Staged);
        Assert.All(report.Changes, change => Assert.True(change.Applied));
        Assert.True(Assert.Single(report.Changes, change => change.Path == "a.json").Staged);
        Assert.False(Assert.Single(report.Changes, change => change.Path == "b.json").Staged);
        using var repo = new Repository(app.Root);
        Assert.Equal(["a.json"], StagedPaths(repo));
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
        var events = new List<UpgradeProgress>();
        var result = await service.RunAsync(request, TestContext.Current.CancellationToken, events.Add);

        var changed = result.Steps.SelectMany(step => step.ChangedFiles);
        Assert.Contains(AppPath.Parse(source), changed);
        Assert.Contains(AppPath.Parse(destination), changed);
        using var repo = new Repository(app.Root);
        Assert.Empty(StagedPaths(repo));
        Assert.False(repo.RetrieveStatus().IsDirty);
        Assert.False(File.Exists(app.PathOf(destination)));
        Assert.True(File.Exists(app.PathOf(source)));
        Assert.Equal(1, result.ExitCode);
        var problem = Assert.IsType<Finding>(result.Problem);
        Assert.Equal("git.ignoredDestination", problem.Code);
        Assert.Equal(AppPath.Parse(destination), Assert.Single(problem.Evidence).Path);
        Assert.Equal(
            UpgradeProgressState.Blocked,
            Assert.Single(events, e => e.State != UpgradeProgressState.Started && e.Id == "workspace.apply").State
        );
    }

    [Fact]
    public async Task CancellationBeforePublicationLeavesTheWorkingCopyAndIndexAlone()
    {
        using var app = new TestAppFolder(OfflineSourceApp());
        CommitEverything(app);
        var request = new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var events = new List<UpgradeProgress>();
        void Observe(UpgradeProgress activity)
        {
            events.Add(activity);
            if (activity is { Id: "upgrade.verify", State: UpgradeProgressState.Started })
                cancellation.Cancel();
        }

        using var service = new AppUpgradeService(CompatibleSdk);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.RunAsync(request, cancellation.Token, Observe)
        );
        Assert.True(cancellation.IsCancellationRequested);
        Assert.Contains(events, e => e is { Id: "upgrade.verify", State: UpgradeProgressState.Started });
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
        Assert.Equal("Upgrade stopped before application", result.Message);
        using var repo = new Repository(app.Root);
        Assert.False(repo.RetrieveStatus().IsDirty);
    }

    [Fact]
    public async Task DirtyCheckoutIsRefusedWithStableCode()
    {
        using var app = new TestAppFolder(OfflineSourceApp());
        CommitEverything(app);
        app.Write(AppPaths.Program, "private work");
        var before = SnapshotFiles(app.Root);

        using var service = new AppUpgradeService(CompatibleSdk);
        var request = new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, false);
        var result = await service.RunAsync(request, TestContext.Current.CancellationToken);

        Assert.False(result.IsValid);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal("checkout.dirty", result.Problem?.Code);
        AssertFilesUnchanged(app.Root, before);
        Assert.Empty(result.Steps);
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

        Assert.Contains(AppPath.Parse(AppPaths.Metadata), step.ChangedFiles);
        using var repo = new Repository(app.Root);
        Assert.Equal(FileStatus.ModifiedInIndex, repo.RetrieveStatus(AppPaths.Metadata));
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
        Assert.Empty(result.Error);
        Assert.Empty(Endpoints.ProjectSteps(result));
        Assert.Equal("sdk.versionFailed", result.Problem?.Code);
        Assert.Contains(Path.GetFullPath(app.PathOf("global.json")), result.Message, StringComparison.Ordinal);
        Assert.Contains("999.0.100", result.Message, StringComparison.Ordinal);
        AssertFilesUnchanged(app.Root, before);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SdkRequirementFailsInRootOrAppFolderRefusesBeforeChangingTheApp(bool appSdkFails)
    {
        using var app = new TestAppFolder(TestApp.MinimalV8());
        var before = SnapshotFiles(app.Root);
        var sdk = new FailingSdk(app.Root, appSdkFails);
        using var service = new AppUpgradeService(sdk.Probe);

        var result = await service.RunAsync(
            new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, AllowDirty: true),
            TestContext.Current.CancellationToken
        );

        Assert.False(result.IsValid);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal("sdk.start", result.Problem?.Code);
        Assert.Contains("SDK requirement failed.", result.Message, StringComparison.Ordinal);
        Assert.Empty(Endpoints.ProjectSteps(result));
        sdk.AssertProbes();
        AssertFilesUnchanged(app.Root, before);
    }

    [Fact]
    public async Task AllowDirtyRunsOnDirtyTreeAndLeavesChangesUnstaged()
    {
        using var app = new TestAppFolder(Names.App("a.json").WithFile("Sibling.txt", "before"));
        CommitEverything(app);
        app.Write("Sibling.txt", "local change");

        using var service = new AppUpgradeService(_ => new TestUpgrade(Names.Adds("one", Names.A)));
        var events = new List<UpgradeProgress>();
        var result = await service.RunAsync(
            new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, AllowDirty: true),
            TestContext.Current.CancellationToken,
            events.Add
        );

        Assert.True(result.IsValid);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            UpgradeProgressState.Skipped,
            Assert.Single(events, e => e.State != UpgradeProgressState.Started && e.Id == "checkout.check").State
        );
        Assert.Equal(
            UpgradeProgressState.Skipped,
            Assert.Single(events, e => e.State != UpgradeProgressState.Started && e.Id == "git.staging").State
        );
        Assert.Null(result.StagingStep);
        Assert.Contains("""["one"]""", app.Text("a.json"), StringComparison.Ordinal);
        using var repo = new Repository(app.Root);
        Assert.Empty(StagedPaths(repo));
        Assert.Equal(FileStatus.ModifiedInWorkdir, repo.RetrieveStatus("a.json"));
        Assert.Equal(FileStatus.ModifiedInWorkdir, repo.RetrieveStatus("Sibling.txt"));
    }

    [Fact]
    public async Task NonGitFolderAppliesChangesAndSkipsStaging()
    {
        using var app = new TestAppFolder(Names.App("a.json"));
        using var service = new AppUpgradeService(_ => new TestUpgrade(Names.Adds("one", Names.A)));

        var events = new List<UpgradeProgress>();
        var result = await service.RunAsync(
            new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, AllowDirty: false),
            TestContext.Current.CancellationToken,
            events.Add
        );

        Assert.True(result.IsValid);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("""["one"]""", app.Text("a.json"), StringComparison.Ordinal);
        var stagingStep = Assert.IsType<UpgradeStep>(result.StagingStep);
        var finding = Assert.Single(stagingStep.Findings);
        Assert.Equal("git.noRepository", finding.Code);
        Assert.Equal(FindingKind.Unchanged, finding.Kind);
        Assert.Equal(
            UpgradeProgressState.Skipped,
            Assert.Single(events, e => e.State != UpgradeProgressState.Started && e.Id == "git.staging").State
        );
        Assert.Null(Repository.Discover(app.Root));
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
                if (ev is { Id: "service.wait", State: UpgradeProgressState.Started })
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

    [Theory]
    [InlineData(UpgradeKinds.V9)]
    [InlineData(null)]
    public async Task StudioProjectModePlumbsConvertPackageReferencesAndStudioRoot(string? kind)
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
        var request = new AppUpgradeRequest(
            kind,
            app.Root,
            StudioRoot: app.Root,
            ConvertPackageReferences: true,
            AllowDirty: true
        );
        var result = await service.RunAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        var project = XDocument.Load(app.PathOf(AppPaths.Project));
        Assert.Equal("net11.0", project.Descendants("TargetFramework").Single().Value);
        Assert.Empty(project.Descendants("PackageReference"));
        Assert.Equal(2, project.Descendants("ProjectReference").Count());

        var repeat = await service.RunAsync(request with { Kind = null }, TestContext.Current.CancellationToken);
        Assert.Equal(0, repeat.ExitCode);
        Assert.All(repeat.Steps, step => Assert.Empty(step.ChangedFiles));
    }

    [Fact]
    public async Task AnUnrelatedProjectWithTheSameNameDoesNotImplyV9()
    {
        using var app = new TestAppFolder(
            TestApp
                .Empty()
                .WithFile(
                    AppPaths.Project,
                    """
                    <Project Sdk="Microsoft.NET.Sdk.Web">
                      <ItemGroup><ProjectReference Include="../other/Altinn.App.Api.csproj" /></ItemGroup>
                    </Project>
                    """
                )
                .WithFile("src/App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj", "<Project />")
        );
        using var service = new AppUpgradeService(CompatibleSdk);
        var result = await service.RunAsync(
            new AppUpgradeRequest(null, app.Root, app.Root, ConvertPackageReferences: true, AllowDirty: true),
            TestContext.Current.CancellationToken
        );

        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.Steps);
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
        var projectStep = Assert.Single(result.Steps, s => s.Id == "project.framework");
        var finding = Assert.Single(projectStep.Findings, f => f.Code == "checkout.missingProject");
        Assert.Equal(FindingKind.Failed, finding.Kind);
        Assert.Empty(SnapshotFiles(app.Root));
    }

    [Theory]
    [InlineData(
        """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="Altinn.App.Api" Version="7.5.0" /></ItemGroup>
            </Project>
            """,
        null,
        "project.unsupportedSource",
        nameof(FindingKind.Failed)
    )]
    [InlineData(
        """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="Altinn.App.Api" /></ItemGroup>
            </Project>
            """,
        """
            <Project>
              <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
              <ItemGroup><PackageVersion Include="Altinn.App.Api" Version="8.11.3" /></ItemGroup>
            </Project>
            """,
        "project.uneditableVersion",
        nameof(FindingKind.Manual)
    )]
    public async Task UnsupportedSourceAndUneditableVersionReturnExitCodeTwoWithoutTouchingFiles(
        string project,
        string? packages,
        string code,
        string kind
    )
    {
        var source = TestApp
            .Empty()
            .WithFile("NuGet.Config", "<configuration><packageSources><clear/></packageSources></configuration>");
        if (packages is not null)
            source = source.WithFile(AppPaths.PackagesPropsName, packages);
        using var app = new TestAppFolder(
            source
                .WithFile(AppPaths.Project, project)
                .WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"model","taskId":"Task_1"}]}""")
        );
        CommitEverything(app);
        var before = SnapshotFiles(app.Root);
        using var service = new AppUpgradeService(CompatibleSdk);

        var result = await service.RunAsync(
            new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, AllowDirty: false),
            TestContext.Current.CancellationToken
        );
        Assert.True(result.IsValid);
        Assert.Equal(2, result.ExitCode);
        Assert.Equal("upgrade failed", result.Message);
        var problem = Assert.IsType<Finding>(result.Problem);
        Assert.Equal((kind, code), (problem.Kind.ToString(), problem.Code));
        Assert.Equal(problem.Message + Environment.NewLine, result.Error);
        Assert.Empty(result.Steps);
        Assert.Null(result.StagingStep);
        AssertFilesUnchanged(app.Root, before);
        using (var repo = new Repository(app.Root))
            Assert.False(repo.RetrieveStatus().IsDirty);
    }

    private static void AssertFilesUnchanged(string root, Dictionary<string, byte[]> before)
    {
        var after = SnapshotFiles(root);
        Assert.Equal(before.Keys.Order(), after.Keys.Order());
        Assert.All(before, file => Assert.Equal(file.Value, after[file.Key]));
    }

    [Fact]
    public async Task CancellationDuringApplyMarksApplyStageCancelled()
    {
        using var app = new TestAppFolder(Names.App("a.json"));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var events = new List<UpgradeProgress>();
        void Observe(UpgradeProgress activity)
        {
            events.Add(activity);
            if (activity is { Id: "workspace.apply", State: UpgradeProgressState.Started })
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

        Assert.Equal(("workspace.apply", UpgradeProgressState.Cancelled), (events[^1].Id, events[^1].State));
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

        public IReadOnlyList<IMigration> Migrations() => [];

        public Task<Verification> Verify(AppDescription before, AppSnapshot after, VerificationRun run) =>
            Task.FromResult(new Verification(null));
    }
}
