using System.Text.Json;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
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
        Assert.NotEmpty(proposed.Assessment.Changes);
        Assert.Empty(proposed.AppliedPaths);
        Assert.Equal(originalIndex, await File.ReadAllBytesAsync(index, token));
        Assert.False(Directory.Exists(Path.Combine(app.Root, "App", "obj")));
        Assert.Contains("net10.0", app.Read("App.csproj"));

        var events = new List<UpgradeProgress>();
        void Observe(UpgradeProgress activity)
        {
            events.Add(activity);
            if (activity is { Phase: UpgradePhase.Apply, State: UpgradeActivityState.Started })
                app.Write("../Sibling.txt", "concurrent");
        }
        var result = await service.RunAsync(request, token, Observe);
        var applied = Assert.IsType<UpgradeSummary>(result.Summary);
        Assert.Equal(proposed.Assessment.Outcome, applied.Outcome);
        Assert.Single(events.Select(e => e.RunId).Distinct());
        Assert.Equal(Enumerable.Range(1, events.Count), events.Select(e => e.Sequence));
        Assert.Equal(UpgradeOperation.WaitForService, events[0].Operation);
        Assert.Equal(UpgradeOperation.Stage, events[^1].Operation);
        Assert.Equal(UpgradeActivityState.Completed, events[^1].State);
        foreach (var group in events.GroupBy(e => (e.Operation, e.RuleId)))
        {
            var terminal = Assert.Single(group, e => e.State != UpgradeActivityState.Started);
            if (group.Count() == 1)
                Assert.True(terminal.State is UpgradeActivityState.Skipped or UpgradeActivityState.Blocked);
            else
                Assert.True(
                    Assert.Single(group, e => e.State == UpgradeActivityState.Started).Sequence < terminal.Sequence
                );
        }
        var finished = events.Where(o => o.State != UpgradeActivityState.Started).ToList();
        Assert.Equal(finished.Count, applied.Operations.Count);
        for (int i = 0; i < finished.Count; i++)
            Assert.Same(finished[i], applied.Operations[i]);
        var assessment = Assert.IsType<UpgradeAssessment>(applied.Assessment);
        Assert.Equal(UpgradeTarget.V9, applied.Target);
        Assert.Equal(proposed.Assessment.SourceDigest, assessment.SourceDigest);
        Assert.Equal(proposed.Assessment.CandidateDigest, assessment.CandidateDigest);
        Assert.Equal(assessment.Operations, applied.Operations.Take(assessment.Operations.Count));
        Assert.DoesNotContain(
            assessment.Operations,
            operation => operation.Phase is UpgradePhase.Apply or UpgradePhase.Finish
        );
        Assert.Equal(assessment.Changes, applied.Changes.Select(receipt => receipt.Proposal));
        var staged = Assert.IsType<UpgradeFinding>(applied.Staging);
        Assert.Same(events[^1].Step, applied.StagingStep);
        Assert.Equal("git.staged", staged.Code);
        Assert.True(staged.RequireDetail<StagedChanges>().Count > 0);
        Assert.All(applied.Changes, change => Assert.True(change.Applied && change.Staged, change.Path));
        using var repo = new Repository(app.Root);
        Assert.Equal(FileStatus.ModifiedInWorkdir, repo.RetrieveStatus("Sibling.txt"));
        Assert.Equal(FileStatus.ModifiedInIndex, repo.RetrieveStatus("App/App.csproj"));
    }

    [Fact]
    public async Task ApplyConflictIdentifiesTheFailurePhaseWithoutStoringTheDiagnostic()
    {
        using var app = new TempAppFolder();
        app.WriteSourceApp();
        app.CommitEverything();
        var request = new AppUpgradeRequest("v9", app.Root, null, false, false);
        var events = new List<UpgradeProgress>();
        void Observe(UpgradeProgress activity)
        {
            events.Add(activity);
            if (activity is { Phase: UpgradePhase.Apply, State: UpgradeActivityState.Started })
                app.Write("App.csproj", "concurrent edit");
        }
        using var service = new AppUpgradeService();
        var result = await service.RunAsync(request, TestContext.Current.CancellationToken, Observe);

        Assert.Equal(1, result.ExitCode);
        var summary = Assert.IsType<UpgradeSummary>(result.Summary);
        var assessment = Assert.IsType<UpgradeAssessment>(summary.Assessment);
        Assert.Equal(UpgradeOutcome.Completed, assessment.Outcome);
        Assert.Equal(UpgradeOutcome.Failed, summary.Outcome);
        Assert.DoesNotContain(assessment.Checks, check => check.Name == "apply");
        Assert.Contains(new UpgradeCheck("apply", UpgradeCheckStatus.Failed), summary.Checks);
        Assert.Equal(UpgradeOperation.Apply, events[^1].Operation);
        Assert.Equal(UpgradeActivityState.Failed, events[^1].State);
        Assert.NotEmpty(summary.Changes);
        Assert.All(summary.Changes, c => Assert.False(c.Applied || c.Staged, c.Path));
        Assert.Equal("concurrent edit", app.Read("App.csproj"));
        Assert.Contains("App/App.csproj", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "The file changed during the upgrade",
            JsonSerializer.Serialize(summary),
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IgnoredTaskPageCannotLeaveOnlyTheSourceDeletionInGit(bool ignoredDuringStaging)
    {
        using var app = new TempAppFolder();
        app.WriteSourceApp();
        app.Write("config/applicationmetadata.json", """{"dataTypes":[{"id":"model","taskId":"Task_1"}]}""");
        app.Write("ui/layout-sets.json", """{"sets":[{"id":"form","tasks":["Task_1"],"dataType":"model"}]}""");
        app.Write("ui/form/layouts/Page.json", """{"data":{"layout":[]}}""");
        const string source = "App/ui/form/layouts/Page.json";
        const string destination = "App/ui/Task_1/layouts/Page.json";
        if (!ignoredDuringStaging)
            app.Write("../.gitignore", destination + "\n");
        app.CommitEverything();

        void Observe(UpgradeProgress activity)
        {
            if (
                ignoredDuringStaging
                && activity is { Operation: UpgradeOperation.Stage, State: UpgradeActivityState.Started }
            )
                app.Write("../.git/info/exclude", destination + "\n");
        }

        var request = new AppUpgradeRequest("v9", app.Root, null, false, false);
        using var service = new AppUpgradeService();
        var result = await service.RunAsync(request, TestContext.Current.CancellationToken, Observe);
        var summary = Assert.IsType<UpgradeSummary>(result.Summary);
        Assert.Contains(summary.Changes, c => c.Path == source && c.Proposal.AfterHash is null);
        Assert.Contains(summary.Changes, c => c.Path == destination && c.Proposal.BeforeHash is null);
        using var repo = new Repository(app.Root);
        using var staged = repo.Diff.Compare<TreeChanges>(repo.Head.Tip.Tree, DiffTargets.Index);
        Assert.Empty(staged);
        Assert.Equal(ignoredDuringStaging, repo.RetrieveStatus().IsDirty);
        Assert.Equal(ignoredDuringStaging, File.Exists(Path.Combine(app.Root, destination)));
        Assert.Equal(!ignoredDuringStaging, File.Exists(Path.Combine(app.Root, source)));
        Assert.Equal(1, result.ExitCode);
        Assert.Equal("git.ignoredDestination", summary.Problem?.Code);
        Assert.Equal(destination, summary.Problem?.Subject);
        Assert.Equal(
            ignoredDuringStaging ? UpgradeActivityState.Completed : UpgradeActivityState.Blocked,
            Assert.Single(summary.Operations, o => o.Operation == UpgradeOperation.Apply).State
        );
        Assert.Equal(
            ignoredDuringStaging ? UpgradeActivityState.Failed : UpgradeActivityState.NotRun,
            Assert.Single(summary.Operations, o => o.Operation == UpgradeOperation.Stage).State
        );
        Assert.Contains(destination, result.Error, StringComparison.Ordinal);
        Assert.All(
            summary.Changes,
            c =>
            {
                Assert.Equal(ignoredDuringStaging, c.Applied);
                Assert.False(c.Staged, c.Path);
            }
        );
    }

    [Fact]
    public async Task StagingFailurePreservesTheReceiptForEveryAppliedFile()
    {
        using var app = new TempAppFolder();
        app.WriteSourceApp();
        app.CommitEverything();
        var request = new AppUpgradeRequest("v9", app.Root, null, false, false);
        var events = new List<UpgradeProgress>();
        void Observe(UpgradeProgress activity)
        {
            events.Add(activity);
            if (activity is { Phase: UpgradePhase.Finish, State: UpgradeActivityState.Started })
                app.Write("App.csproj", "concurrent edit");
        }
        using var service = new AppUpgradeService();
        var result = await service.RunAsync(request, TestContext.Current.CancellationToken, Observe);

        Assert.Equal(1, result.ExitCode);
        var summary = Assert.IsType<UpgradeSummary>(result.Summary);
        Assert.Equal(UpgradeOutcome.Failed, summary.Outcome);
        var assessment = Assert.IsType<UpgradeAssessment>(summary.Assessment);
        Assert.Equal(UpgradeOutcome.Completed, assessment.Outcome);
        Assert.DoesNotContain(assessment.Checks, check => check.Name == "staging");
        Assert.Contains(new UpgradeCheck("staging", UpgradeCheckStatus.Failed), summary.Checks);
        Assert.NotNull(summary.Problem);
        Assert.Equal("git.concurrentEdit", summary.Problem.Code);
        Assert.Equal("App/App.csproj", summary.Problem.Subject);
        Assert.Same(summary.Staging, summary.Problem);
        Assert.DoesNotContain(UpgradePresentation.Steps(result), step => step.RuleId == "git.staging");
        Assert.Equal("git.staging", summary.Problem.RuleId);
        Assert.Same(summary.Problem, Assert.Single(Assert.IsType<UpgradeStep>(events[^1].Step).Findings));
        Assert.Equal(UpgradeOperation.Stage, events[^1].Operation);
        Assert.Equal(UpgradeActivityState.Failed, events[^1].State);
        var project = Assert.Single(summary.Changes, receipt => receipt.Path == "App/App.csproj");
        Assert.Same(Assert.Single(assessment.Changes, change => change.Path == project.Path), project.Proposal);
        Assert.All(summary.Changes, c => Assert.True(c.Applied && !c.Staged, c.Path));
        Assert.Equal("concurrent edit", app.Read("App.csproj"));
        using var repo = new Repository(app.Root);
        Assert.Equal(FileStatus.ModifiedInWorkdir, repo.RetrieveStatus("App/App.csproj"));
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
            if (activity is { Phase: UpgradePhase.Verify, State: UpgradeActivityState.Started })
                cancellation.Cancel();
        }
        using var service = new AppUpgradeService();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.RunAsync(request, cancellation.Token, Observe)
        );
        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal(UpgradeOperation.Verify, events[^1].Operation);
        Assert.Equal(UpgradeActivityState.Cancelled, events[^1].State);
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
        Assert.Empty(Assert.IsType<UpgradeSummary>(result.Summary).Changes);
        using var repo = new Repository(app.Root);
        Assert.False(repo.RetrieveStatus().IsDirty);
    }

    [Fact]
    public async Task ProgressAndResultStepsShareRuleIds()
    {
        using var app = new TempAppFolder();
        app.WriteSourceApp();
        app.Write("ui/layout-sets.json", """{"sets":[{"id":"form","tasks":["Task_1"]}]}""");
        app.Write("ui/form/layouts/Page.json", """{"data":{"layout":[]}}""");
        var token = TestContext.Current.CancellationToken;
        using var service = new AppUpgradeService();
        var observed = new List<string>();
        var request = new AppUpgradeRequest("v9", app.Root, null, false, false);
        var result = await service.RunAsync(
            request,
            token,
            activity =>
            {
                if (activity is { RuleId: { } rule, State: UpgradeActivityState.Started })
                    observed.Add(rule);
            }
        );
        Assert.NotEmpty(observed);
        var summary = Assert.IsType<UpgradeSummary>(result.Summary);
        Assert.Equal(
            observed,
            summary.Operations.Select(op => op.Step).OfType<UpgradeStep>().Select(step => step.RuleId)
        );
        var missing = Assert.Single(summary.Findings, f => f.Code == "task.defaultDataType.missing");
        Assert.Equal(UpgradeSeverity.Manual, missing.Severity);
        Assert.Equal("layouts.tasks", missing.RuleId);
        Assert.Equal(UpgradeDisposition.Manual, missing.Disposition);
        Assert.Equal("connectDataModel", missing.ActionId);
        Assert.Equal("Task_1", missing.Subject);
        var mapping = Assert.Single(missing.Evidence);
        Assert.Equal("App/ui/layout-sets.json", mapping.Path);
        Assert.Equal("form", mapping.Layout?.LayoutSetId);
    }

    [Fact]
    public async Task DirtyCheckoutHasAStableRefusalCodeWithoutPersistingLocalDiagnostics()
    {
        using var app = new TempAppFolder();
        app.WriteSourceApp();
        app.CommitEverything();
        app.Write("Program.cs", "private work");
        using var service = new AppUpgradeService();
        var request = new AppUpgradeRequest("v9", app.Root, null, false, false);
        var result = await service.RunAsync(request, TestContext.Current.CancellationToken);
        Assert.False(result.IsValid);
        var report = Assert.IsType<UpgradeSummary>(result.Summary);
        var check = Assert.Single(report.Checks, check => check.Status == UpgradeCheckStatus.Failed);
        Assert.Equal("checkout.dirty", check.Code);
        Assert.Null(report.Assessment);
        Assert.Empty(report.Changes);
        Assert.Empty(report.Findings);
        Assert.Equal("private work", app.Read("Program.cs"));
    }

    [Fact]
    public async Task UnavailableSdkReturnsTheOriginalBadRequest()
    {
        using var app = new TempAppFolder();
        app.Write("App.csproj", "<Project/>");
        var failure = UpgradeFinding.Failed(
            "sdk.start",
            new SdkSelection(app.Root, V9SdkRequirement.MinimumVersion, StartError: "SDK unavailable")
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
