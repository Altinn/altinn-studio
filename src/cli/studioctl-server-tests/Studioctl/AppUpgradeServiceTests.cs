using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.StudioctlServer.Studioctl;
using LibGit2Sharp;
using NuGet.Versioning;
using LegacyOutcome = Altinn.Studio.Cli.Upgrade.UpgradeOutcome;
using TestAppFolder = Studioctl.Tests.UpgradeV2.AppFolder;
using V2Engine = Altinn.Studio.Cli.UpgradeV2.UpgradeEngine;
using V2Request = Altinn.Studio.Cli.UpgradeV2.UpgradeRequest;
using V2Step = Altinn.Studio.Cli.UpgradeV2.UpgradeStep;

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
    public async Task PlanAndApplyAgreeAndStageOnlyTheProposedChanges()
    {
        using var app = new TestAppFolder(OfflineSourceApp().WithFile("Sibling.txt", "before"));
        CommitEverything(app);
        var token = TestContext.Current.CancellationToken;
        var request = new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, false);
        using var service = new AppUpgradeService(CompatibleSdk);
        var index = Path.Combine(app.Root, ".git", "index");
        var originalIndex = await File.ReadAllBytesAsync(index, token);

        var proposed = await new V2Engine().Plan(
            new V2Request(app.Root, new V8ToV9Upgrade(CompatibleSdk)),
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
        Assert.Equal(
            proposed.Outcome == Altinn.Studio.Cli.UpgradeV2.UpgradeOutcome.Completed
                ? LegacyOutcome.Completed
                : LegacyOutcome.Manual,
            result.Outcome
        );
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
        var eventSteps = result.Events.Select(ev => ev.Step).OfType<V2Step>().ToArray();
        Assert.All(eventSteps, step => Assert.Contains(step.Id, startedIds));
        Assert.Equivalent(
            result.Steps.Select(step => step.Id).Append("git.staging"),
            eventSteps.Select(step => step.Id)
        );
        Assert.Equal(proposed.Steps.Select(step => step.Id), result.Steps.Select(step => step.Id));

        var stagingStep = Assert.IsType<V2Step>(result.StagingStep);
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
            Assert.Equal(LegacyOutcome.Failed, result.Outcome);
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
        Assert.Equal(LegacyOutcome.Failed, result.Outcome);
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
        Assert.Equal(LegacyOutcome.Refused, result.Outcome);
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
        Assert.Equal(LegacyOutcome.Refused, result.Outcome);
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
        Assert.Equal(LegacyOutcome.Refused, result.Outcome);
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
}
