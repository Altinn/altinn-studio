using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using ToolAppFolder = Altinn.Studio.Cli.Upgrade.AppFolder;

namespace Studioctl.Tests.Upgrade;

/// <summary>The build of the upgraded app at the end of the upgrade.</summary>
public sealed class BuildCheckTests
{
    private static readonly string _root = Path.Combine(Path.GetTempPath(), "app");

    private static ToolAppFolder Folder(string root, params string[] files) =>
        new(
            root,
            UpgradeRun.Snapshot(files.Aggregate(TestApp.Empty(), (app, file) => app.WithFile(file, "x"))),
            (_, _, _) => { }
        );

    private static async Task<IReadOnlyList<Finding>> Check(
        Func<ToolAppFolder, AppPath, CancellationToken, Task<BuildResult>> build
    )
    {
        var run = new ToolRun(TestContext.Current.CancellationToken);
        await new V8ToV9Upgrade(build: build).CheckBuild(Folder(_root), AppPath.Parse(AppPaths.Project), run);
        return run.Findings;
    }

    private static Task<IReadOnlyList<Finding>> Check(int exitCode, params BuildError[] errors) =>
        Check((_, _, _) => Task.FromResult(new BuildResult(exitCode, [.. errors])));

    [Fact]
    public void ReadsEachErrorOnceRelativeToTheApp()
    {
        var project = Path.Combine(_root, "App", "App.csproj");
        var task = Path.Combine(_root, "App", "Code", "FailServiceTask.cs");
        var process = Path.Combine(_root, "App", "config", "process", "process.bpmn");

        var errors = Dotnet.BuildErrors(
            $"""
              Determining projects to restore...
            {task}(9,32): error CS0535: 'FailServiceTask' does not implement 'IServiceTask.DefineExecute' [{project}]
            {process}(64,7): error ALTINNAPP1030: Exclusive gateway 'G' reads ["gatewayAction"] [{project}]
            {task}(9,32): error CS0535: 'FailServiceTask' does not implement 'IServiceTask.DefineExecute' [{project}]
            {task}(12,5): warning CS1998: This async method lacks 'await' operators [{project}]
            CSC : error CS5001: Program does not contain a static 'Main' method [{project}]
            """,
            Folder(_root, "App/Code/FailServiceTask.cs", "App/config/process/process.bpmn")
        );

        Assert.Equal(
            [
                new BuildError(
                    Path.Combine("App", "Code", "FailServiceTask.cs")
                        + "(9,32): error CS0535: 'FailServiceTask' does not implement 'IServiceTask.DefineExecute'",
                    AppPath.Parse("App/Code/FailServiceTask.cs"),
                    9
                ),
                new BuildError(
                    Path.Combine("App", "config", "process", "process.bpmn")
                        + "(64,7): error ALTINNAPP1030: Exclusive gateway 'G' reads [\"gatewayAction\"]",
                    AppPath.Parse("App/config/process/process.bpmn"),
                    64
                ),
                new BuildError("CSC : error CS5001: Program does not contain a static 'Main' method", null, 0),
            ],
            errors
        );
    }

    [Fact]
    public void MakesPathsRelativeWhenTheFolderIsBehindALink()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating a link on Windows needs extra rights.");
        var root = Directory.CreateTempSubdirectory("build-check-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "target", "copy"));
            Directory.CreateSymbolicLink(Path.Combine(root, "link"), Path.Combine(root, "target"));
            // The temporary folder on macOS is itself behind a link, to the same path under /private.
            var real = Directory.Exists("/private" + root) ? "/private" + root : root;

            var errors = Dotnet.BuildErrors(
                $"{real}/target/copy/App/A.cs(1,1): error CS0001: x\n{root}/link/copy/App/B.cs(1,1): error CS0001: x",
                Folder(Path.Combine(root, "link", "copy"))
            );

            Assert.Equal(
                ["App/A.cs(1,1): error CS0001: x", "App/B.cs(1,1): error CS0001: x"],
                errors.Select(error => error.Text)
            );
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ListsTheErrorsForAPerson()
    {
        var path = AppPath.Parse("App/A.cs");

        var findings = await Check(1, new BuildError("App/A.cs(3,1): error CS0001: x", path, 3));

        Assert.Equal(["project.buildFailed", "project.buildError"], findings.Select(finding => finding.Code));
        Assert.All(findings, finding => Assert.Equal(FindingKind.Manual, finding.Kind));
        Assert.StartsWith(
            "The upgraded app does not build yet: dotnet build reports 1 error(s).",
            findings[0].Message,
            StringComparison.Ordinal
        );
        Assert.Equal([new Evidence(path, 3)], findings[1].Evidence);
    }

    [Fact]
    public async Task CutsALongListShort()
    {
        var findings = await Check(
            1,
            [
                .. Enumerable
                    .Range(1, V8ToV9Upgrade.MaxBuildErrors + 3)
                    .Select(line => new BuildError($"A.cs({line},1): error CS0001: x", null, 0)),
            ]
        );

        Assert.Equal(V8ToV9Upgrade.MaxBuildErrors + 2, findings.Count);
        Assert.StartsWith("... and 3 more.", findings[^1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReportsNothingWhenTheAppBuilds() => Assert.Empty(await Check(0));

    [Fact]
    public async Task AFailedBuildWithoutErrorLinesIsStillReported() =>
        Assert.Contains("exited with 1", Assert.Single(await Check(1)).Message, StringComparison.Ordinal);

    [Fact]
    public async Task ABuildThatCannotRunIsLeftToAPerson()
    {
        var findings = await Check((_, _, _) => throw new IOException("No space left"));

        Assert.Equal(("project.buildNotRun", FindingKind.Manual), (findings[0].Code, findings[0].Kind));
    }

    [Fact]
    public async Task ABuildThatFailsMakesTheUpgradeOneThatNeedsAPerson()
    {
        using var app = new AppFolder(TestApp.Empty().WithFile("App/a.txt", "x"));
        var upgrade = new TestUpgrade
        {
            Verifying = run => run.Report(Finding.Manual("project.buildFailed", "The app does not build.")),
        };

        var plan = await new UpgradeEngine().Plan(
            new UpgradeRequest(app.Root, upgrade),
            null,
            TestContext.Current.CancellationToken
        );

        Assert.Equal(UpgradeOutcome.Manual, plan.Outcome);
    }
}
