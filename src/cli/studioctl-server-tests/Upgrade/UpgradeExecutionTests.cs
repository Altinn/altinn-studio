using System.Text.Json;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.StudioctlServer.Studioctl;
using LibGit2Sharp;
using Microsoft.AspNetCore.Http;
using Studioctl.Tests.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade;

public sealed class UpgradeExecutionTests
{
    [Fact]
    public async Task PlanAndApplyAgreeAndStageOnlyTheProposedChanges()
    {
        using var app = new TempAppFolder();
        app.WriteSourceApp();
        app.Write("../Sibling.txt", "before");
        app.CommitEverything();
        var token = TestContext.Current.CancellationToken;
        var request = new AppUpgradeRequest("v9", app.Root, null, false, false);
        using var service = new AppUpgradeService();
        var index = Path.Combine(app.Root, ".git", "index");
        var originalIndex = await File.ReadAllBytesAsync(index, token);
        using var proposed = await new UpgradeEngine().Plan(
            new UpgradeRequest(app.Root, UpgradeTarget.V9),
            cancellationToken: token
        );
        Assert.True(proposed.CanApply, proposed.Error);
        Assert.NotEmpty(proposed.Changes);
        Assert.Empty(proposed.AppliedPaths);
        Assert.Equal(originalIndex, await File.ReadAllBytesAsync(index, token));
        Assert.False(Directory.Exists(Path.Combine(app.Root, "App", "obj")));
        Assert.Contains("net10.0", app.Read("App.csproj"));

        var events = new List<UpgradeProgress>();
        void Observe(UpgradeProgress activity)
        {
            events.Add(activity);
            if (activity is { Id: "workspace.apply", State: UpgradeProgressState.Started })
                app.Write("../Sibling.txt", "concurrent");
        }
        var result = await service.RunAsync(request, token, Observe);
        Assert.True(result.IsValid);
        Assert.Equal(proposed.Outcome, result.Outcome);
        Assert.Equal("service.wait", events[0].Id);
        Assert.Equal("git.staging", events[^1].Id);
        Assert.Equal(UpgradeProgressState.Completed, events[^1].State);
        foreach (var group in events.Select((ev, index) => (Event: ev, Index: index)).GroupBy(item => item.Event.Id))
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
        Assert.Equal(finished, result.Events);
        var startedIds = events
            .Where(e => e.State == UpgradeProgressState.Started)
            .Select(e => e.Id)
            .ToHashSet(StringComparer.Ordinal);
        var eventSteps = result.Events.Select(ev => ev.Step).OfType<UpgradeStep>().ToArray();
        Assert.All(eventSteps, step => Assert.Contains(step.RuleId, startedIds));
        Assert.Equal(
            [.. result.Steps.Select(step => step.RuleId), "git.staging"],
            eventSteps.Select(step => step.RuleId)
        );
        var stagingStep = Assert.IsType<UpgradeStep>(result.StagingStep);
        var staged = Assert.Single(stagingStep.Findings);
        Assert.Equal("git.staged", staged.Code);
        var stagedPaths = Assert.IsAssignableFrom<IReadOnlySet<string>>(result.StagedPaths);
        Assert.Equivalent(proposed.Changes.Select(c => c.Path), result.Changes.Select(c => c.Path));
        Assert.All(result.Changes, change => Assert.Contains(change.Path, stagedPaths));
        using var repo = new Repository(app.Root);
        Assert.Equal(FileStatus.ModifiedInWorkdir, repo.RetrieveStatus("Sibling.txt"));
        Assert.Equal(FileStatus.ModifiedInIndex, repo.RetrieveStatus("App/App.csproj"));
    }

    [Fact]
    public async Task PublicationFailureIdentifiesTheFailurePhase()
    {
        using var app = new TempAppFolder();
        app.WriteSourceApp();
        app.CommitEverything();
        var projectFile = Path.Combine(app.Root, "App", "App.csproj");
        var request = new AppUpgradeRequest("v9", app.Root, null, false, false);
        var events = new List<UpgradeProgress>();
        void Observe(UpgradeProgress activity)
        {
            events.Add(activity);
            if (activity is { Id: "workspace.apply", State: UpgradeProgressState.Started })
                File.SetAttributes(projectFile, File.GetAttributes(projectFile) | FileAttributes.ReadOnly);
        }
        using var service = new AppUpgradeService();
        try
        {
            var result = await service.RunAsync(request, TestContext.Current.CancellationToken, Observe);

            Assert.Equal(1, result.ExitCode);
            Assert.Equal(UpgradeOutcome.Failed, result.Outcome);
            Assert.Equal("checkout.publicationFailed", result.Problem?.Code);
            Assert.Equal("workspace.apply", events[^1].Id);
            Assert.Equal(UpgradeProgressState.Failed, events[^1].State);
            Assert.NotEmpty(result.Changes);
            Assert.Null(result.StagingStep);
            Assert.Empty(Assert.IsAssignableFrom<IReadOnlySet<string>>(result.StagedPaths));
            Assert.Contains("net10.0", app.Read("App.csproj"), StringComparison.Ordinal);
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
        using var app = new TempAppFolder();
        app.WriteSourceApp();
        app.Write("config/applicationmetadata.json", """{"dataTypes":[{"id":"model","taskId":"Task_1"}]}""");
        app.Write("ui/layout-sets.json", """{"sets":[{"id":"form","tasks":["Task_1"],"dataType":"model"}]}""");
        app.Write("ui/form/layouts/Page.json", """{"data":{"layout":[]}}""");
        const string source = "App/ui/form/layouts/Page.json";
        const string destination = "App/ui/Task_1/layouts/Page.json";
        app.Write("../.gitignore", destination + "\n");
        app.CommitEverything();

        var request = new AppUpgradeRequest("v9", app.Root, null, false, false);
        using var service = new AppUpgradeService();
        var result = await service.RunAsync(request, TestContext.Current.CancellationToken);
        Assert.Contains(result.Changes, c => c.Path == source && c.AfterHash is null);
        Assert.Contains(result.Changes, c => c.Path == destination && c.BeforeHash is null);
        using var repo = new Repository(app.Root);
        using var staged = repo.Diff.Compare<TreeChanges>(repo.Head.Tip.Tree, DiffTargets.Index);
        Assert.Empty(staged);
        Assert.False(repo.RetrieveStatus().IsDirty);
        Assert.False(File.Exists(Path.Combine(app.Root, destination)));
        Assert.True(File.Exists(Path.Combine(app.Root, source)));
        Assert.Equal(1, result.ExitCode);
        var problem = Assert.IsType<UpgradeFinding>(result.Problem);
        Assert.Equal("git.ignoredDestination", problem.Code);
        Assert.Equal(destination, Assert.Single(problem.Evidence).Path.Value);
        Assert.Equal(UpgradeProgressState.Blocked, Assert.Single(result.Events, e => e.Id == "workspace.apply").State);
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlySet<string>>(result.StagedPaths));
    }

    [Fact]
    public async Task CancellationBeforePublicationLeavesTheWorkingCopyAndIndexAlone()
    {
        using var app = new TempAppFolder();
        app.WriteSourceApp();
        app.CommitEverything();
        var request = new AppUpgradeRequest("v9", app.Root, null, false, false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var events = new List<UpgradeProgress>();
        void Observe(UpgradeProgress activity)
        {
            events.Add(activity);
            if (activity is { Id: "workspace.verify", State: UpgradeProgressState.Started })
                cancellation.Cancel();
        }
        using var service = new AppUpgradeService();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.RunAsync(request, cancellation.Token, Observe)
        );
        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal("workspace.verify", events[^1].Id);
        Assert.Equal(UpgradeProgressState.Cancelled, events[^1].State);
        using var repo = new Repository(app.Root);
        Assert.False(repo.RetrieveStatus().IsDirty);
        Assert.False(Directory.Exists(Path.Combine(app.Root, "App", "obj")));
    }

    [Fact]
    public async Task UnavailableTargetLeavesAllApplicationFilesIntact()
    {
        using var app = new TempAppFolder();
        app.Write("../NuGet.Config", "<configuration><packageSources><clear/></packageSources></configuration>");
        app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.8.0" />
                <PackageReference Include="Swashbuckle.AspNetCore" Version="6.5.0" />
              </ItemGroup>
            </Project>
            """
        );
        app.Write("ui/form/layouts/Page.json", """{"data":{"layout":[{"id":"a","type":"Header"}]}}""");
        app.CommitEverything();
        using var service = new AppUpgradeService();
        var result = await service.RunAsync(
            new AppUpgradeRequest("v9", app.Root, null, false, false),
            TestContext.Current.CancellationToken
        );
        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Changes);
        using var repo = new Repository(app.Root);
        Assert.False(repo.RetrieveStatus().IsDirty);
    }

    [Fact]
    public async Task DirtyCheckoutIsRefusedWithStableCode()
    {
        using var app = new TempAppFolder();
        app.WriteSourceApp();
        app.CommitEverything();
        app.Write("Program.cs", "private work");
        using var service = new AppUpgradeService();
        var request = new AppUpgradeRequest("v9", app.Root, null, false, false);
        var result = await service.RunAsync(request, TestContext.Current.CancellationToken);
        Assert.False(result.IsValid);
        Assert.Equal(UpgradeOutcome.Refused, result.Outcome);
        Assert.Equal("checkout.dirty", result.Problem?.Code);
        Assert.Empty(result.Changes);
        Assert.Empty(result.Findings);
        Assert.Equal("private work", app.Read("Program.cs"));
    }

    [Fact]
    public async Task UnavailableSdkReturnsTheOriginalBadRequest()
    {
        using var app = new TempAppFolder();
        app.Write("App.csproj", "<Project/>");
        var failure = UpgradeFinding.Failed(
            "sdk.start",
            $"dotnet could not be started for {app.Root}: SDK unavailable."
        );
        using var service = new AppUpgradeService((_, _, _) => Task.FromResult<UpgradeFinding?>(failure));
        var request = new AppUpgradeRequest("v9", app.Root, null, false, false);
        var response = await Endpoints.RunUpgrade(service, request, TestContext.Current.CancellationToken);
        Assert.Equal(
            StatusCodes.Status400BadRequest,
            Assert.IsAssignableFrom<IStatusCodeHttpResult>(response).StatusCode
        );
        var value = Assert.IsAssignableFrom<IValueHttpResult>(response).Value;
        var json = JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web);
        Assert.Equal("message", Assert.Single(json.EnumerateObject()).Name);
        Assert.Contains("SDK unavailable", json.GetProperty("message").GetString(), StringComparison.Ordinal);
    }
}
