using System.Text;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class DependentProjectsTests
{
    private const string Id = "project.dependentProjects";

    private const string DefaultAppProject = """
        <Project Sdk="Microsoft.NET.Sdk.Web">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
          </PropertyGroup>
        </Project>
        """;

    private static TestApp AppWith(string? appProject = null) =>
        TestApp.Empty().WithFile(AppPaths.Project, appProject ?? DefaultAppProject);

    private static string TestProject(string properties, string reference = @"..\App\App.csproj") =>
        $"""
            <Project Sdk="Microsoft.NET.Sdk">

              <PropertyGroup>
                {properties}
                <IsTestProject>true</IsTestProject>
              </PropertyGroup>

              <ItemGroup>
                <ProjectReference Include="{reference}" />
              </ItemGroup>

            </Project>
            """;

    private static Task<UpgradeRun> Run(TestApp app) => UpgradeRun.Of(app, new DependentProjects());

    [Fact]
    public async Task OnAnAppWithOnlyTheAppProjectChangesNothing()
    {
        var run = await Run(AppWith());

        Assert.Equal(DefaultAppProject, run.Text(AppPaths.Project));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Empty(step.ChangedFiles);
        Assert.Empty(step.Findings);
    }

    [Fact]
    public async Task MovesTestProjectToTheAppsTargetFramework()
    {
        var run = await Run(
            AppWith().WithFile("Tests/Tests.csproj", TestProject("<TargetFramework>net8.0</TargetFramework>"))
        );

        Assert.Equal(TestProject("<TargetFramework>net10.0</TargetFramework>"), run.Text("Tests/Tests.csproj"));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal([AppPath.Parse("Tests/Tests.csproj")], step.ChangedFiles);
        var finding = Assert.Single(step.Findings);
        Assert.Equal((FindingKind.Changed, "project.dependentMoved"), (finding.Kind, finding.Code));
        Assert.Equal("Tests/Tests.csproj moved from net8.0 to net10.0.", finding.Message);
    }

    [Fact]
    public async Task MatchesReferencesWrittenWithForwardSlashes()
    {
        var run = await Run(
            AppWith()
                .WithFile(
                    "test/App.Tests/App.Tests.csproj",
                    TestProject("<TargetFramework>net8.0</TargetFramework>", "../../App/App.csproj")
                )
        );

        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Contains(
            "<TargetFramework>net10.0</TargetFramework>",
            run.Text("test/App.Tests/App.Tests.csproj"),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task KeepsTheProjectFilesByteOrderMark()
    {
        var content = TestProject("<TargetFramework>net8.0</TargetFramework>");
        var run = await Run(AppWith().WithFile("Tests/Tests.csproj", "\uFEFF" + content));

        var file = run.Result.Find(AppPath.Parse("Tests/Tests.csproj"));
        Assert.NotNull(file);
        Assert.True(file.Content.Bytes.Span.StartsWith(Encoding.UTF8.Preamble));
        Assert.Equal(
            TestProject("<TargetFramework>net10.0</TargetFramework>"),
            Encoding.UTF8.GetString(file.Content.Bytes.Span[Encoding.UTF8.Preamble.Length..])
        );
    }

    [Fact]
    public async Task KeepsWindowsLineEndings()
    {
        var content = TestProject("<TargetFramework>net8.0</TargetFramework>").ReplaceLineEndings("\r\n");
        var run = await Run(AppWith().WithFile("Tests/Tests.csproj", content));

        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Equal(content.Replace("net8.0", "net10.0", StringComparison.Ordinal), run.Text("Tests/Tests.csproj"));
    }

    [Fact]
    public async Task EditsTheElementRatherThanACommentedOutCopy()
    {
        const string properties =
            "<!-- <TargetFramework>net8.0</TargetFramework> --> <TargetFramework>net8.0</TargetFramework>";
        var run = await Run(AppWith().WithFile("Tests/Tests.csproj", TestProject(properties)));

        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Equal(
            TestProject(
                "<!-- <TargetFramework>net8.0</TargetFramework> --> <TargetFramework>net10.0</TargetFramework>"
            ),
            run.Text("Tests/Tests.csproj")
        );
    }

    [Fact]
    public async Task HandlesCDataLiteralTargetFramework()
    {
        var run = await Run(
            AppWith()
                .WithFile("Tests/Tests.csproj", TestProject("<TargetFramework><![CDATA[net8.0]]></TargetFramework>"))
        );

        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Equal(TestProject("<TargetFramework>net10.0</TargetFramework>"), run.Text("Tests/Tests.csproj"));
    }

    [Fact]
    public async Task KeepsThePlatformSuffixAndStripsAppPlatformSuffix()
    {
        var app = AppWith(
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>net10.0-windows</TargetFramework>
                  </PropertyGroup>
                </Project>
                """
            )
            .WithFile("Tests/Tests.csproj", TestProject("<TargetFramework>net8.0-windows</TargetFramework>"))
            .WithFile("PlainTests/PlainTests.csproj", TestProject("<TargetFramework>net8.0</TargetFramework>"));

        var run = await Run(app);

        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Equal(TestProject("<TargetFramework>net10.0-windows</TargetFramework>"), run.Text("Tests/Tests.csproj"));
        Assert.Equal(
            TestProject("<TargetFramework>net10.0</TargetFramework>"),
            run.Text("PlainTests/PlainTests.csproj")
        );
    }

    [Fact]
    public async Task AcceptsAnUppercaseFrameworkName()
    {
        var run = await Run(
            AppWith().WithFile("Tests/Tests.csproj", TestProject("<TargetFramework>NET8.0</TargetFramework>"))
        );

        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Equal(TestProject("<TargetFramework>net10.0</TargetFramework>"), run.Text("Tests/Tests.csproj"));
    }

    [Fact]
    public async Task MovesProjectsThatReachTheAppThroughAnotherProject()
    {
        var app = AppWith()
            .WithFile("TestUtils/TestUtils.csproj", TestProject("<TargetFramework>net8.0</TargetFramework>"))
            .WithFile(
                "Tests/Tests.csproj",
                TestProject("<TargetFramework>net8.0</TargetFramework>", @"..\TestUtils\TestUtils.csproj")
            );

        var run = await Run(app);

        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Contains("net10.0", run.Text("TestUtils/TestUtils.csproj"), StringComparison.Ordinal);
        Assert.Contains("net10.0", run.Text("Tests/Tests.csproj"), StringComparison.Ordinal);
        Assert.Equal(2, step.Findings.Count(f => f.Kind == FindingKind.Changed && f.Code == "project.dependentMoved"));
    }

    [Fact]
    public async Task LeavesProjectsThatDoNotReferenceTheAppAlone()
    {
        const string tool = """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """;

        var run = await Run(AppWith().WithFile("Tools/Tools.csproj", tool));

        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Equal(tool, run.Text("Tools/Tools.csproj"));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Theory]
    [InlineData("bin")]
    [InlineData("obj")]
    [InlineData(".hidden")]
    public async Task IgnoresBuildOutputAndHiddenFolders(string folder)
    {
        var copy = TestProject("<TargetFramework>net8.0</TargetFramework>", @"..\..\App\App.csproj");
        var path = $"{folder}/Tests/Tests.csproj";

        var run = await Run(AppWith().WithFile(path, copy));

        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Equal(copy, run.Text(path));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task FindsProjectsUpToTheMaximumDepth()
    {
        var folders = Enumerable.Range(1, DependentProjects.MaxProjectDepth).Select(i => $"d{i}").ToArray();
        var reference = string.Concat(Enumerable.Repeat(@"..\", folders.Length)) + @"App\App.csproj";
        var deepestPath = string.Join('/', [.. folders, "Tests.csproj"]);
        var tooDeepPath = string.Join('/', [.. folders, "d", "Tests.csproj"]);
        var tooDeep = TestProject("<TargetFramework>net8.0</TargetFramework>", @"..\" + reference);

        var run = await Run(
            AppWith()
                .WithFile(deepestPath, TestProject("<TargetFramework>net8.0</TargetFramework>", reference))
                .WithFile(tooDeepPath, tooDeep)
        );

        Assert.Contains("net10.0", run.Text(deepestPath), StringComparison.Ordinal);
        Assert.Equal(tooDeep, run.Text(tooDeepPath));
    }

    [Theory]
    [InlineData("net10.0")]
    [InlineData("net11.0")]
    public async Task OnAProjectAlreadyAtOrAboveTheTargetFrameworkChangesNothing(string framework)
    {
        var content = TestProject($"<TargetFramework>{framework}</TargetFramework>");
        var run = await Run(AppWith().WithFile("Tests/Tests.csproj", content));

        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(content, run.Text("Tests/Tests.csproj"));
        Assert.Empty(step.ChangedFiles);
        Assert.Empty(step.Findings);
    }

    [Theory]
    [InlineData(
        "<TargetFrameworks>net8.0;net9.0</TargetFrameworks>",
        "project.dependentMultiTarget",
        "TargetFrameworks"
    )]
    [InlineData("<TargetFramework>netstandard2.1</TargetFramework>", "project.dependentUnsupported", "netstandard2.1")]
    [InlineData(
        "<Major>8</Major>\n    <TargetFramework>net$(Major).0</TargetFramework>",
        "project.dependentComputed",
        "net$(Major).0"
    )]
    [InlineData(
        "<TestFramework>net8.0</TestFramework>\n    <TargetFramework>$(TestFramework)</TargetFramework>",
        "project.dependentComputed",
        "$(TestFramework)"
    )]
    [InlineData("", "project.dependentComputed", "Directory.Build.props")]
    [InlineData(
        "<TargetFramework Condition=\"'$(OS)' == 'Windows_NT'\">net8.0</TargetFramework>",
        "project.dependentComputed",
        "conditionally"
    )]
    [InlineData(
        "<TargetFramework>net8.0</TargetFramework>\n    <TargetFramework>net9.0</TargetFramework>",
        "project.dependentComputed",
        "more than once"
    )]
    public async Task OnANonLiteralOrInheritedFrameworkAsksForManualFollowUp(
        string properties,
        string expectedCode,
        string expectedHint
    )
    {
        var content = TestProject(properties);
        var run = await Run(AppWith().WithFile("Tests/Tests.csproj", content));

        Assert.Equal(content, run.Text("Tests/Tests.csproj"));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Manual, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal((FindingKind.Manual, expectedCode), (finding.Kind, finding.Code));
        Assert.Contains(expectedHint, finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DependentProjectInheritingFromDirectoryBuildPropsIsLeftToAPerson()
    {
        var project = TestProject("");
        const string props = """
            <Project>
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """;

        var run = await Run(
            AppWith().WithFile("Tests/Directory.Build.props", props).WithFile("Tests/Tests.csproj", project)
        );

        Assert.Equal(project, run.Text("Tests/Tests.csproj"));
        Assert.Equal(props, run.Text("Tests/Directory.Build.props"));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Manual, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal((FindingKind.Manual, "project.dependentComputed"), (finding.Kind, finding.Code));
        Assert.Contains("Directory.Build.props", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DependentProjectWithImportIsLeftToAPerson()
    {
        const string project = """
            <Project Sdk="Microsoft.NET.Sdk">
              <Import Project="common.props" />
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="..\App\App.csproj" />
              </ItemGroup>
            </Project>
            """;

        var run = await Run(AppWith().WithFile("Tests/Tests.csproj", project));

        Assert.Equal(project, run.Text("Tests/Tests.csproj"));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Manual, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal((FindingKind.Manual, "project.dependentComputed"), (finding.Kind, finding.Code));
        Assert.Contains("imports", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnreadableProjectFileReportsManualReadingProblemAndBlocksMigration()
    {
        var run = await Run(AppWith().WithFile("Tests/Tests.csproj", "<Project"));

        var read = run.Step(Scheduler.ReadingId);
        Assert.Equal(StepStatus.Manual, read.Status);
        Assert.Contains(read.Findings, f => f.Evidence.Any(e => e.Path == AppPath.Parse("Tests/Tests.csproj")));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Blocked, step.Status);
        Assert.Contains(Scheduler.ReadingId, step.BlockedBy);
    }

    [Fact]
    public async Task NonUtf8ProjectFileReportsManualReadingProblemAndBlocksMigration()
    {
        var latin1 = Encoding.Latin1.GetBytes(
            "<?xml version=\"1.0\" encoding=\"iso-8859-1\"?>\n<!-- Tester for bønder -->\n"
                + TestProject("<TargetFramework>net8.0</TargetFramework>")
        );

        var run = await Run(AppWith().WithFile("Tests/Tests.csproj", latin1));

        var read = run.Step(Scheduler.ReadingId);
        Assert.Equal(StepStatus.Manual, read.Status);
        Assert.Equal(StepStatus.Blocked, run.Step(Id).Status);
        var file = run.Result.Find(AppPath.Parse("Tests/Tests.csproj"));
        Assert.NotNull(file);
        Assert.Equal(latin1, file.Content.Bytes.ToArray());
    }

    [Fact]
    public async Task AppWithoutSingleLiteralFrameworkLeavesDependentsAlone()
    {
        var tests = TestProject("<TargetFramework>net8.0</TargetFramework>");
        var run = await Run(AppWith("<Project Sdk=\"Missing.Sdk\" />").WithFile("Tests/Tests.csproj", tests));

        Assert.Equal(tests, run.Text("Tests/Tests.csproj"));
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Empty(run.Step(Id).Findings);
    }
}
