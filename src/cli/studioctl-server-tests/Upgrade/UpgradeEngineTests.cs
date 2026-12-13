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
        Assert.Equal(UpgradeOutcome.Manual, plan.Assessment.Outcome);
        Assert.True(plan.CanApply, plan.Error);
        Assert.Contains(progress, p => p.Phase == UpgradePhase.Analyze);
        Assert.Contains(progress, p => p.Phase == UpgradePhase.Plan);
        Assert.Equal(UpgradePhase.Verify, progress[^1].Phase);
        Assert.NotEmpty(plan.Assessment.Steps);
        Assert.Contains(plan.Assessment.Checks, check => check.Name == "analysis");
        Assert.NotNull(plan.Assessment.SourceDigest);
        Assert.NotNull(plan.Assessment.CandidateDigest);
        Assert.NotEqual(plan.Assessment.SourceDigest, plan.Assessment.CandidateDigest);
        var missing = Assert.Single(plan.Assessment.Findings, f => f.Code == "task.defaultDataType.missing");
        Assert.Equal(UpgradeSeverity.Manual, missing.Severity);
        Assert.Equal("layouts.tasks", missing.RuleId);
        Assert.Contains(progress, step => step.RuleId == missing.RuleId);
        Assert.Contains(plan.Assessment.Steps, step => step.RuleId == missing.RuleId);
        var location = Assert.Single(missing.Evidence);
        Assert.Equal("App/" + mapping, location.Path);
        Assert.Equal(
            Convert.ToHexStringLower(SHA256.HashData(app.ReadBytes(mapping))),
            plan.Assessment.EvidenceHashes[location.Path]
        );
        Assert.DoesNotContain(plan.Assessment.Changes, c => c.Path == location.Path);
        var project = Assert.Single(plan.Assessment.Changes, c => c.Path == "App/App.csproj");
        Assert.NotEmpty(project.Owners);
        Assert.Contains("net10.0", app.Read("App.csproj"), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Join(app.Root, "App", "obj")));

        if (plan.Assessment.Changes is IList<UpgradeChange> list)
            Assert.Throws<NotSupportedException>(() => list[0] = project with { Path = "Sibling.txt" });

        var applied = new List<string>();
        plan.Apply(applied.Add, token);
        Assert.Equivalent(plan.Assessment.Changes.Select(c => c.Path), applied);
        Assert.Equal(applied, plan.AppliedPaths);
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
        Assert.True(plan.Assessment.Changes.Count >= 2);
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
        Assert.Equal(installed, Assert.Single(plan.AppliedPaths));
        foreach (var change in plan.Assessment.Changes)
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

    [Theory]
    [InlineData("new file")]
    [InlineData("edit")]
    [InlineData("delete")]
    public async Task RetainedPlansRejectSourceDriftOutsideTheWriteSet(string mutation)
    {
        using var app = new TempAppFolder();
        app.WriteSourceApp();
        const string resource = "config/texts/resource.nb.json";
        var path = app.Write(resource, """{"resources":[{"id":"custom","value":"first"}]}""");
        var token = TestContext.Current.CancellationToken;
        using var plan = await new UpgradeEngine().Plan(
            new UpgradeRequest(app.Root, UpgradeTarget.V9),
            cancellationToken: token
        );
        Assert.True(plan.CanApply, plan.Error);
        Assert.DoesNotContain(plan.Assessment.Changes, c => c.Path == "App/" + resource);
        switch (mutation)
        {
            case "new file":
                app.Write("config/texts/resource.en.json", "{}");
                break;
            case "edit":
                app.Write(resource, "{}");
                break;
            case "delete":
                File.Delete(path);
                break;
        }

        Assert.Throws<IOException>(() => plan.Apply(cancellationToken: token));
        Assert.Empty(plan.AppliedPaths);
        Assert.False(plan.CanApply);
        Assert.Contains("net10.0", app.Read("App.csproj"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicationOwnsTheWorkspaceAndReceiptEvenWhenAnObserverDisposesThePlan(bool fail)
    {
        using var app = new TempAppFolder();
        app.WriteSourceApp();
        var token = TestContext.Current.CancellationToken;
        using var plan = await new UpgradeEngine().Plan(
            new UpgradeRequest(app.Root, UpgradeTarget.V9),
            cancellationToken: token
        );
        Assert.True(plan.Assessment.Changes.Count >= 2, plan.Error);

        void Observe(string path)
        {
            Assert.False(plan.CanApply);
            Assert.Equal(path, plan.AppliedPaths[^1]);
            plan.Dispose();
            if (fail)
                throw new IOException("observer failed");
        }

        if (fail)
        {
            var error = Assert.Throws<IOException>(() => plan.Apply(Observe, token));
            Assert.Equal("observer failed", error.Message);
            var path = Assert.Single(plan.AppliedPaths);
            Assert.True(plan.Assessment.Changes.Single(c => c.Path == path).MatchesProposedContent(app.Root));
        }
        else
        {
            plan.Apply(Observe, token);
            Assert.Equivalent(plan.Assessment.Changes.Select(c => c.Path), plan.AppliedPaths);
        }
        Assert.Throws<ObjectDisposedException>(() => plan.Apply(cancellationToken: token));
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
        Assert.NotEmpty(plan.Assessment.Changes);
        plan.Dispose();
        Assert.False(plan.CanApply);
        Assert.Throws<ObjectDisposedException>(() => plan.Apply(cancellationToken: token));
        Assert.Contains("net10.0", app.Read("App.csproj"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FrontendUpgradeRetiresOnlyTheMovedLayoutsFolderWhenEmpty(bool newChild)
    {
        using var app = new TempAppFolder();
        app.Write(
            "views/Home/Index.cshtml",
            """<script src="/altinn-app-frontend/3/altinn-app-frontend.js"></script>"""
        );
        app.Write("config/texts/resource.nb.json", """{"resources":[]}""");
        app.Write(
            "config/applicationmetadata.json",
            """{"dataTypes":[{"id":"model","taskId":"Task_1","appLogic":{"classRef":"Example.Model"}}]}"""
        );
        var page = app.Write("ui/layouts/Page.json", """{"data":{"layout":[]}}""");
        app.Write("ui/layouts/assets/notes.txt", "keep");
        var layouts = Path.GetDirectoryName(page);
        Assert.NotNull(layouts);
        var unrelated = Directory.CreateDirectory(Path.Join(app.Root, "other"));
        var token = TestContext.Current.CancellationToken;
        var engine = new UpgradeEngine();
        var request = new UpgradeRequest(app.Root, UpgradeTarget.FrontendV4);
        using var plan = await engine.Plan(request, cancellationToken: token);

        Assert.True(plan.CanApply, plan.Error);
        Assert.True(File.Exists(page));
        if (newChild)
            Directory.CreateDirectory(Path.Join(layouts, "local"));

        plan.Apply(cancellationToken: token);

        Assert.True(File.Exists(Path.Join(app.Root, "App/ui/form/layouts/Page.json")));
        Assert.Equal("keep", app.Read("ui/form/layouts/assets/notes.txt"));
        Assert.False(File.Exists(page));
        Assert.False(Directory.Exists(Path.Join(layouts, "assets")));
        Assert.True(Directory.Exists(unrelated.FullName));
        Assert.Equal(newChild, Directory.Exists(Path.Join(layouts, "local")));
        Assert.Equal(newChild, Directory.Exists(layouts));
        if (!newChild)
        {
            using var repeat = await engine.Plan(request, cancellationToken: token);
            Assert.True(repeat.CanApply, repeat.Error);
            Assert.DoesNotContain("No layouts folder found", repeat.Output, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(UpgradeTarget.BackendV8, UpgradeOutcome.Unsupported)]
    [InlineData(UpgradeTarget.FrontendV4, UpgradeOutcome.Failed)]
    [InlineData(UpgradeTarget.V9, UpgradeOutcome.Refused)]
    public async Task NoCandidateIsExposedOnFailure(UpgradeTarget target, UpgradeOutcome expected)
    {
        using var app = new TempAppFolder();
        app.Write("App.csproj", "<Project/>");
        var engine = new UpgradeEngine(
            (_, _, _) => Task.FromResult<UpgradeFinding?>(UpgradeFinding.Failed("sdk.start"))
        );
        var token = TestContext.Current.CancellationToken;
        using var plan = await engine.Plan(new UpgradeRequest(app.Root, target), cancellationToken: token);
        Assert.Equal(expected, plan.Assessment.Outcome);
        Assert.False(plan.CanApply);
        Assert.Null(plan.Assessment.CandidateDigest);
        Assert.Empty(plan.Assessment.Changes);
        if (target == UpgradeTarget.V9)
            Assert.Equal("sdk.start", plan.Assessment.Problem?.Code);
        else
            Assert.NotEmpty(plan.Error);
        Assert.DoesNotContain("studioctl-upgrade-", plan.Error, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => plan.Apply(cancellationToken: token));
        Assert.Equal("<Project/>", app.Read("App.csproj"));
    }
}
