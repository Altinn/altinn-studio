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
        app.Write("../Sibling.txt", "before");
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
        Assert.Contains(progress, p => p.Id == "sdk.check");
        Assert.Contains(progress, p => p.Id == "workspace.copy");
        Assert.Equal("workspace.verify", progress[^1].Id);
        Assert.Equal(UpgradeProgressState.Completed, progress[^1].State);
        Assert.NotEmpty(plan.Steps);
        var missing = Assert.Single(plan.Findings, f => f.Code == "layouts.missingDataType");
        Assert.Equal(UpgradeFindingKind.Manual, missing.Kind);
        Assert.Equal("layouts.tasks", missing.RuleId);
        Assert.Contains(progress, step => step.Id == missing.RuleId);
        Assert.Contains(plan.Steps, step => step.RuleId == missing.RuleId);
        var location = Assert.Single(missing.Evidence);
        Assert.Equal("App/" + mapping, location.Path.Value);
        Assert.DoesNotContain(plan.Changes, c => c.Path == location.Path.Value);
        var project = Assert.Single(plan.Changes, c => c.Path == "App/App.csproj");
        Assert.NotEmpty(project.Owners);
        Assert.Contains("net10.0", app.Read("App.csproj"), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Join(app.Root, "App", "obj")));

        if (plan.Changes is IList<UpgradeChange> list)
            Assert.Throws<NotSupportedException>(() => list[0] = project with { Path = "Sibling.txt" });

        var applied = new List<string>();
        plan.Apply(applied.Add, token);
        Assert.Equivalent(plan.Changes.Select(c => c.Path), applied);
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
        Assert.Equal(installed, Assert.Single(plan.AppliedPaths));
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
            (_, _, _) => Task.FromResult<UpgradeFinding?>(UpgradeFinding.Failed("sdk.start", "dotnet could not start"))
        );
        var token = TestContext.Current.CancellationToken;
        using var plan = await engine.Plan(new UpgradeRequest(app.Root, target), cancellationToken: token);
        Assert.Equal(expected, plan.Outcome);
        Assert.False(plan.CanApply);
        Assert.Empty(plan.Changes);
        if (target == UpgradeTarget.V9)
            Assert.Equal("sdk.start", plan.Problem?.Code);
        else
            Assert.NotEmpty(plan.Error);
        Assert.DoesNotContain("studioctl-upgrade-", plan.Error, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => plan.Apply(cancellationToken: token));
        Assert.Equal("<Project/>", app.Read("App.csproj"));
    }
}
