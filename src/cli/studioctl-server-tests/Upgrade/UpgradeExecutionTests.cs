using System.Text.Json;
using Altinn.Studio.StudioctlServer.Studioctl;
using Altinn.Studio.StudioctlServer.Upgrades;
using Altinn.Studio.StudioctlServer.Upgrades.Tests;
using Altinn.Studio.StudioctlServer.Upgrades.Tests.v8Tov9;
using LibGit2Sharp;
using Microsoft.AspNetCore.Http;

namespace Studioctl.Tests.Upgrade;

public sealed class UpgradeExecutionTests
{
    [Fact]
    public async Task PreviewAndApplyAgreeAndStageOnlyTheProposedChanges()
    {
        using var app = new TempAppFolder();
        app.WriteSourceApp();
        app.CommitEverything();
        var token = TestContext.Current.CancellationToken;
        var request = new AppUpgradeRequest("v9", app.Root, null, false, false);
        using var service = new AppUpgradeService();
        var index = Path.Combine(app.Root, ".git", "index");
        var originalIndex = await File.ReadAllBytesAsync(index, token);
        var preview = await service.RunAsync(request, new UpgradeRun("v9", true), token);
        var proposed = Assert.IsType<UpgradeSummary>(preview.Summary);
        Assert.True(preview.ExitCode is 0 or 3, preview.Error);
        Assert.NotEmpty(proposed.Changes);
        Assert.All(proposed.Changes, c => Assert.False(c.Applied || c.Staged));
        Assert.Equal(originalIndex, await File.ReadAllBytesAsync(index, token));
        Assert.False(Directory.Exists(Path.Combine(app.Root, "App", "obj")));
        Assert.Contains("net10.0", app.Read("App.csproj"));

        var run = new UpgradeRun(
            "v9",
            false,
            activity =>
            {
                if (activity.Phase == "Apply")
                    app.Write("../Sibling.txt", "concurrent");
            }
        );
        var result = await service.RunAsync(request, run, token);
        Assert.Equal(preview.ExitCode, result.ExitCode);
        var applied = Assert.IsType<UpgradeSummary>(result.Summary);
        Assert.Equal(proposed.SourceDigest, applied.SourceDigest);
        Assert.Equal(proposed.CandidateDigest, applied.CandidateDigest);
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
        var run = new UpgradeRun(
            "v9",
            false,
            activity =>
            {
                if (activity.Phase == "Apply")
                    app.Write("App.csproj", "concurrent edit");
            }
        );
        using var service = new AppUpgradeService();
        var result = await service.RunAsync(request, run, TestContext.Current.CancellationToken);

        Assert.Equal(1, result.ExitCode);
        var summary = Assert.IsType<UpgradeSummary>(result.Summary);
        Assert.Contains(new UpgradeCheck("apply", "failed"), summary.Checks);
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

    [Fact]
    public async Task StagingFailurePreservesTheReceiptForEveryAppliedFile()
    {
        using var app = new TempAppFolder();
        app.WriteSourceApp();
        app.CommitEverything();
        var request = new AppUpgradeRequest("v9", app.Root, null, false, false);
        var run = new UpgradeRun(
            "v9",
            false,
            activity =>
            {
                if (activity.Phase == "Finish")
                    app.Write("App.csproj", "concurrent edit");
            }
        );
        using var service = new AppUpgradeService();
        var result = await service.RunAsync(request, run, TestContext.Current.CancellationToken);

        Assert.Equal(1, result.ExitCode);
        var summary = Assert.IsType<UpgradeSummary>(result.Summary);
        Assert.Equal("failed", summary.Outcome);
        Assert.Contains(new UpgradeCheck("staging", "failed"), summary.Checks);
        Assert.Contains(summary.Changes, c => c.Path == "App/App.csproj");
        Assert.All(summary.Changes, c => Assert.True(c.Applied && !c.Staged, c.Path));
        Assert.Equal("concurrent edit", app.Read("App.csproj"));
        using var repo = new Repository(app.Root);
        Assert.Equal(FileStatus.ModifiedInWorkdir, repo.RetrieveStatus("App/App.csproj"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationBeforePublicationLeavesTheWorkingCopyAndIndexAlone(bool preview)
    {
        using var app = new TempAppFolder();
        app.WriteSourceApp();
        app.CommitEverything();
        var request = new AppUpgradeRequest("v9", app.Root, null, false, false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var run = new UpgradeRun(
            "v9",
            preview,
            activity =>
            {
                if (activity.Phase == "Verify")
                    cancellation.Cancel();
            }
        );
        using var service = new AppUpgradeService();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.RunAsync(request, run, cancellation.Token)
        );
        Assert.True(cancellation.IsCancellationRequested);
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
        var context = new DefaultHttpContext();
        await using var body = new MemoryStream();
        context.Response.Body = body;

        var request = new AppUpgradeRequest("v9", app.Root, null, false, false);
        await Endpoints.StreamUpgrade(service, request, context.Response, true, token);
        body.Position = 0;
        using var reader = new StreamReader(body);
        var observed = new HashSet<string>(StringComparer.Ordinal);
        while (await reader.ReadLineAsync(token) is { } line)
        {
            using var frame = JsonDocument.Parse(line);
            var root = frame.RootElement;
            if (root.GetProperty("type").GetString() == "progress")
            {
                if (root.TryGetProperty("ruleId", out var rule))
                    observed.Add(Assert.IsType<string>(rule.GetString()));
                continue;
            }
            var steps = root.GetProperty("result").GetProperty("steps").EnumerateArray();
            var completed = steps
                .Where(s => s.TryGetProperty("ruleId", out _))
                .Select(s => Assert.IsType<string>(s.GetProperty("ruleId").GetString()));
            Assert.NotEmpty(observed);
            Assert.True(observed.IsSubsetOf(completed));
            var findings = root.GetProperty("result").GetProperty("report").GetProperty("findings").EnumerateArray();
            var missing = Assert.Single(
                findings,
                f => f.GetProperty("code").GetString() == "task.defaultDataType.missing"
            );
            Assert.Equal("manual", missing.GetProperty("severity").GetString());
            Assert.Equal("layouts.tasks", missing.GetProperty("ruleId").GetString());
            Assert.Equal("manual", missing.GetProperty("disposition").GetString());
            Assert.Equal("connectDataModel", missing.GetProperty("actionId").GetString());
            Assert.Equal("Task_1", missing.GetProperty("subject").GetString());
            var mapping = Assert.Single(missing.GetProperty("evidence").EnumerateArray());
            Assert.Equal("App/ui/layout-sets.json", mapping.GetProperty("path").GetString());
            Assert.Equal("form", mapping.GetProperty("layout").GetProperty("layoutSetId").GetString());
            return;
        }
        Assert.Fail("Missing terminal upgrade result");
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
        var check = Assert.Single(report.Checks, check => check.Status == "failed");
        Assert.Equal("checkout.dirty", check.Code);
        Assert.Empty(report.SourceDigest);
        Assert.Empty(report.Changes);
        Assert.Empty(report.Findings);
        Assert.Equal("private work", app.Read("Program.cs"));
    }

    [Fact]
    public async Task FlushesProgressBeforeTheSdkCheckCompletes()
    {
        using var app = new TempAppFolder();
        app.Write("App.csproj", "<Project/>");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var gate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var service = new AppUpgradeService((_, _, ct) => gate.Task.WaitAsync(ct));
        var context = new DefaultHttpContext();
        var pipe = new System.IO.Pipelines.Pipe();
        await using var writer = pipe.Writer.AsStream();
        using var reader = new StreamReader(pipe.Reader.AsStream());
        context.Response.Body = writer;
        var request = new AppUpgradeRequest("v9", app.Root, null, false, false);
        var response = Endpoints.StreamUpgrade(service, request, context.Response, true, token);
        var first = await reader.ReadLineAsync(token);
        Assert.NotNull(first);
        using var progress = JsonDocument.Parse(first);
        Assert.Equal("progress", progress.RootElement.GetProperty("type").GetString());
        Assert.False(response.IsCompleted);
        gate.SetResult("SDK unavailable");
        await response;
        await writer.FlushAsync(token);
        await pipe.Writer.CompleteAsync();
        var lines = (await reader.ReadToEndAsync(token)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        using var final = JsonDocument.Parse(lines[^1]);
        Assert.Equal("result", final.RootElement.GetProperty("type").GetString());
        var result = final.RootElement.GetProperty("result");
        Assert.Equal("SDK unavailable", result.GetProperty("error").GetString());
        Assert.Equal(1, result.GetProperty("exitCode").GetInt32());
        var report = result.GetProperty("report");
        Assert.Equal("failed", report.GetProperty("outcome").GetString());
        var failure = Assert.Single(
            report.GetProperty("checks").EnumerateArray(),
            c => c.GetProperty("status").GetString() == "failed"
        );
        Assert.Equal("sdk.unavailable", failure.GetProperty("code").GetString());
        Assert.DoesNotContain("SDK unavailable", report.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(
            progress.RootElement.GetProperty("runId").GetString(),
            final.RootElement.GetProperty("runId").GetString()
        );
    }
}
