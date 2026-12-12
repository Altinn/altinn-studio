using System.Security.Cryptography;
using Altinn.Studio.Cli.Upgrade;
using Studioctl.Tests.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade;

/// <summary>Exercises the same public API as any consumer, without a server, Git repository or CLI.</summary>
public sealed class UpgradeEngineTests
{
    [Fact]
    public async Task PlanningReturnsVerifiedChangesAndEvidenceWithoutPublishingAnything()
    {
        using var app = new TempAppFolder();
        app.WriteSourceApp();
        const string mapping = "ui/layout-sets.json";
        app.Write(mapping, """{"sets":[{"id":"form","tasks":["Task_1"]}]}""");
        app.Write("ui/form/layouts/Page.json", """{"data":{"layout":[]}}""");
        var progress = new List<UpgradeProgress>();
        var token = TestContext.Current.CancellationToken;
        using var plan = await new UpgradeEngine().Plan(
            new UpgradeRequest(app.Root, UpgradeTarget.V9),
            progress.Add,
            token
        );
        Assert.Equal(UpgradeOutcome.Manual, plan.Outcome);
        Assert.True(plan.CanApply, plan.Error);
        Assert.Contains(progress, p => p.Phase == "Analyze");
        Assert.Contains(progress, p => p.Phase == "Plan");
        Assert.Equal("Verify", progress[^1].Phase);
        Assert.NotEmpty(plan.Steps);
        Assert.Contains(plan.Checks, check => check.Name == "analysis");
        Assert.NotNull(plan.SourceDigest);
        Assert.NotNull(plan.CandidateDigest);
        Assert.NotEqual(plan.SourceDigest, plan.CandidateDigest);
        var missing = Assert.Single(plan.Findings, f => f.Code == "task.defaultDataType.missing");
        var location = Assert.Single(missing.Evidence);
        Assert.Equal("App/" + mapping, location.Path);
        Assert.Equal(
            Convert.ToHexStringLower(SHA256.HashData(app.ReadBytes(mapping))),
            plan.EvidenceHashes[location.Path]
        );
        Assert.DoesNotContain(plan.Changes, c => c.Path == location.Path);
        var project = Assert.Single(plan.Changes, c => c.Path == "App/App.csproj");
        Assert.NotEmpty(project.Owners);
        Assert.Contains("net10.0", app.Read("App.csproj"), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Join(app.Root, "App", "obj")));

        if (plan.Changes is IList<UpgradeChange> list)
            Assert.Throws<NotSupportedException>(() => list[0] = project with { Path = "Sibling.txt" });

        var applied = new List<string>();
        plan.Apply(applied.Add, token);
        Assert.Equivalent(plan.Changes.Select(c => c.Path), applied);
        Assert.Contains("net11.0", app.Read("App.csproj"), StringComparison.Ordinal);
        Assert.Equal("before", app.Read("../Sibling.txt"));
        Assert.False(Directory.Exists(Path.Join(app.Root, ".git")));
        Assert.False(plan.CanApply);
        Assert.Throws<InvalidOperationException>(() => plan.Apply(cancellationToken: token));
    }

    [Fact]
    public async Task InterruptedApplyReportsOnlyFilesThatWereActuallyInstalled()
    {
        using var app = new TempAppFolder();
        app.WriteSourceApp();
        var token = TestContext.Current.CancellationToken;
        using var plan = await new UpgradeEngine().Plan(
            new UpgradeRequest(app.Root, UpgradeTarget.V9),
            cancellationToken: token
        );
        Assert.True(plan.CanApply, plan.Error);
        Assert.True(plan.Changes.Count >= 2);
        var applied = new List<string>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        Assert.ThrowsAny<OperationCanceledException>(() =>
            plan.Apply(
                path =>
                {
                    applied.Add(path);
                    stop.Cancel();
                },
                stop.Token
            )
        );
        var installed = Assert.Single(applied);
        foreach (var change in plan.Changes)
        {
            var path = Path.Combine(app.Root, change.Path);
            string? actual = File.Exists(path)
                ? Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(path, token)))
                : null;
            Assert.Equal(change.Path == installed ? change.AfterHash : change.BeforeHash, actual);
        }
        Assert.False(plan.CanApply);
        Assert.Throws<InvalidOperationException>(() => plan.Apply(cancellationToken: token));
    }

    [Fact]
    public async Task DiscardingAPlanLeavesTheCheckoutAlone()
    {
        using var app = new TempAppFolder();
        app.WriteSourceApp();
        var token = TestContext.Current.CancellationToken;
        using var plan = await new UpgradeEngine().Plan(
            new UpgradeRequest(app.Root, UpgradeTarget.V9),
            cancellationToken: token
        );
        Assert.True(plan.CanApply, plan.Error);
        Assert.NotEmpty(plan.Changes);
        plan.Dispose();
        Assert.False(plan.CanApply);
        Assert.Throws<ObjectDisposedException>(() => plan.Apply(cancellationToken: token));
        Assert.Contains("net10.0", app.Read("App.csproj"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(UpgradeTarget.BackendV8, UpgradeOutcome.Unsupported)]
    [InlineData(UpgradeTarget.FrontendV4, UpgradeOutcome.Failed)]
    [InlineData(UpgradeTarget.V9, UpgradeOutcome.Refused)]
    public async Task NoCandidateIsExposedOnFailure(UpgradeTarget target, UpgradeOutcome expected)
    {
        using var app = new TempAppFolder();
        app.Write("App.csproj", "<Project/>");
        var engine = new UpgradeEngine((_, _, _) => Task.FromResult<string?>("No SDK available"));
        var token = TestContext.Current.CancellationToken;
        using var plan = await engine.Plan(new UpgradeRequest(app.Root, target), cancellationToken: token);
        Assert.Equal(expected, plan.Outcome);
        Assert.False(plan.CanApply);
        Assert.Null(plan.CandidateDigest);
        Assert.Empty(plan.Changes);
        Assert.NotEmpty(plan.Error);
        Assert.DoesNotContain("studioctl-upgrade-", plan.Error, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => plan.Apply(cancellationToken: token));
        Assert.Equal("<Project/>", app.Read("App.csproj"));
    }
}
