using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Studioctl.Tests.Upgrade;

public sealed class StudioProjectsTests : IDisposable
{
    private const string FrameworkId = "project.framework";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("studioctl-studio-projects-");

    public void Dispose() => _root.Delete(recursive: true);

    private static V8ToV9Upgrade UpgradeWithStudioProjects(string? studioRoot) =>
        new(
            (_, minimum, _) => Task.FromResult<DotnetSdk>(new DotnetSdk.Compatible(minimum)),
            new V9ProjectMode.UseStudioProjects(studioRoot)
        );

    private static V8ToV9Upgrade DefaultUpgrade() =>
        new((_, minimum, _) => Task.FromResult<DotnetSdk>(new DotnetSdk.Compatible(minimum)));

    private void WriteFile(string relativePath, string content)
    {
        var full = Path.Combine(_root.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full) ?? _root.FullName);
        File.WriteAllText(full, content);
    }

    private void WriteStudioSourceProjects(string studioSubfolder, params string[] packages)
    {
        Directory.CreateDirectory(Path.Combine(_root.FullName, studioSubfolder, "src", "App"));
        foreach (var (packageId, segments) in StudioProjects.ConvertiblePackages)
        {
            if (packages.Length > 0 && !packages.Contains(packageId, StringComparer.OrdinalIgnoreCase))
                continue;
            WriteFile(Path.Combine([studioSubfolder, .. segments]), "<Project />");
        }
    }

    private string WriteConvertibleApp(string appSubfolder, string extraPackages = "", string framework = "net10.0")
    {
        var appRoot = Path.Combine(_root.FullName, appSubfolder);
        WriteFile(
            $"{appSubfolder}/{AppPaths.Project}",
            $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>{framework}</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.11.3" />
                <PackageReference Include="Altinn.App.Core" Version="8.11.3" />
                {extraPackages}
              </ItemGroup>
            </Project>
            """
        );
        WriteFile(
            $"{appSubfolder}/{AppPaths.Dockerfile}",
            "FROM mcr.microsoft.com/dotnet/sdk:8.0-alpine AS build\nFROM mcr.microsoft.com/dotnet/aspnet:8.0-alpine AS final\n"
        );
        WriteFile(
            $"{appSubfolder}/Tests/Tests.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup><ProjectReference Include="../App/App.csproj" /></ItemGroup>
            </Project>
            """
        );
        WriteFile(
            $"{appSubfolder}/App/Properties/launchSettings.json",
            """{"profiles":{"App":{"commandName":"Project","dotnetRunMessages":true}}}"""
        );
        WriteFile(
            $"{appSubfolder}/App/schema.json",
            """{"$schema":"https://altinncdn.no/schemas/json/layout/layout.schema.v1.json"}"""
        );
        return appRoot;
    }

    [Fact]
    public void InspectReportsMissingRootMissingSrcAppAndOutsideRoot()
    {
        var appRoot = Path.Combine(_root.FullName, "app");
        Directory.CreateDirectory(appRoot);

        Assert.IsType<StudioProjects.RootRequired>(StudioProjects.Inspect(null, appRoot));
        Assert.IsType<StudioProjects.RootRequired>(StudioProjects.Inspect("   ", appRoot));

        var noSrcApp = Path.Combine(_root.FullName, "empty-studio");
        Directory.CreateDirectory(noSrcApp);
        var missingApp = Assert.IsType<StudioProjects.MissingAppFolder>(StudioProjects.Inspect(noSrcApp, appRoot));
        Assert.Equal(Path.GetFullPath(noSrcApp), missingApp.StudioRoot);

        var otherStudio = Path.Combine(_root.FullName, "other-studio");
        Directory.CreateDirectory(Path.Combine(otherStudio, "src", "App"));
        var outside = Assert.IsType<StudioProjects.OutsideRoot>(StudioProjects.Inspect(otherStudio, appRoot));
        Assert.Equal(Path.GetFullPath(otherStudio), outside.StudioRoot);
    }

    [Fact]
    public void InspectResolvesRelativePathsForExistingProjectsAndNullForMissingOnes()
    {
        var studioRoot = Path.Combine(_root.FullName, "studio");
        WriteStudioSourceProjects("studio", "Altinn.App.Api", "Altinn.App.Core");
        var appRoot = Path.Combine(studioRoot, "src", "test", "apps", "sample");
        Directory.CreateDirectory(Path.Combine(appRoot, "App"));

        var ready = Assert.IsType<StudioProjects.Ready>(StudioProjects.Inspect(studioRoot, appRoot));

        var byId = ready.Targets.ToDictionary(target => target.PackageId, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(
            Path.GetRelativePath(
                Path.Combine(appRoot, "App"),
                Path.Combine(studioRoot, "src", "App", "backend", "src", "Altinn.App.Api", "Altinn.App.Api.csproj")
            ),
            byId["Altinn.App.Api"].RelativePath
        );
        Assert.Equal(
            Path.GetRelativePath(
                Path.Combine(appRoot, "App"),
                Path.Combine(studioRoot, "src", "App", "backend", "src", "Altinn.App.Core", "Altinn.App.Core.csproj")
            ),
            byId["Altinn.App.Core"].RelativePath
        );
        Assert.Null(byId["Altinn.Codelists"].RelativePath);
        Assert.Null(byId["Altinn.FileAnalyzers"].RelativePath);
    }

    [Fact]
    public void FindParentBuildPropsDiscoversParentWithinStudioOrGitBoundary()
    {
        var studio = Path.Combine(_root.FullName, "studio");
        var appsDir = Path.Combine(studio, "src", "test", "apps");
        var appRoot = Path.Combine(appsDir, "frontend-test");
        Directory.CreateDirectory(Path.Combine(appRoot, "App"));
        WriteFile(
            "studio/src/test/apps/Directory.Build.props",
            """
            <Project>
              <ItemGroup>
                <ProjectReference Include="../../App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj" />
                <ProjectReference Include="../../App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj" />
              </ItemGroup>
            </Project>
            """
        );

        // Without a .git or Studio boundary, does not walk above the app directory.
        Assert.Null(StudioProjects.FindParentBuildProps(appRoot));

        // With Studio root boundary, inherits the shared parent Directory.Build.props.
        var viaStudio = StudioProjects.FindParentBuildProps(appRoot, studio);
        Assert.NotNull(viaStudio);
        Assert.Equal(2, viaStudio.Projects.Count);

        // With a .git boundary at the enclosing repo root, discovers it without an explicit studioRoot too.
        Directory.CreateDirectory(Path.Combine(studio, ".git"));
        var viaGit = StudioProjects.FindParentBuildProps(appRoot);
        Assert.NotNull(viaGit);
        Assert.Equal(2, viaGit.Projects.Count);

        // A local Directory.Build.props stops MSBuild from walking further up.
        WriteFile("studio/src/test/apps/frontend-test/Directory.Build.props", "<Project />");
        Assert.Null(StudioProjects.FindParentBuildProps(appRoot, studio));
    }

    [Theory]
    [InlineData("")]
    [InlineData(".Experimental")]
    public async Task ProjectFrameworkConvertsConvertiblePackagesKeepsOtherPackagesAndIsIdempotent(string suffix)
    {
        var ready = new StudioProjects.Ready(
            "/studio",
            [
                new(
                    "Altinn.App.Core",
                    "/studio/src/App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj",
                    "../../App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj"
                ),
                new(
                    "Altinn.App.Api",
                    "/studio/src/App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj",
                    "../../App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj"
                ),
                new(
                    "Altinn.Codelists",
                    "/studio/src/App/codelists/src/Altinn.Codelists/Altinn.Codelists.csproj",
                    "../../App/codelists/src/Altinn.Codelists/Altinn.Codelists.csproj"
                ),
                new(
                    "Altinn.FileAnalyzers",
                    "/studio/src/App/fileanalyzers/src/Altinn.FileAnalyzers/Altinn.FileAnalyzers.csproj",
                    "../../App/fileanalyzers/src/Altinn.FileAnalyzers/Altinn.FileAnalyzers.csproj"
                ),
            ]
        );
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Project,
                $"""
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Altinn.App.Api{suffix}" Version="9.0.0-preview.7" />
                    <PackageReference Include="Altinn.App.Core{suffix}" Version="9.0.0-preview.7" />
                    <PackageReference Include="Altinn.Codelists" Version="8.0.1" />
                    <PackageReference Include="Altinn.FileAnalyzers" Version="1.0.0" />
                    <PackageReference Include="Other.Package" Version="1.0.0" />
                  </ItemGroup>
                </Project>
                """
            );

        // No V9Packages.Value is supplied — Studio project mode must never look up NuGet versions.
        var run = await UpgradeRun.Of(app, new ProjectFramework(ready));

        var step = run.Step(FrameworkId);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(["project.sourceReferences", "project.frameworkMoved"], step.Findings.Select(f => f.Code));

        var doc = XDocument.Parse(run.Text(AppPaths.Project));
        Assert.Equal("net11.0", doc.Descendants("TargetFramework").Single().Value);
        Assert.DoesNotContain("NoWarn", run.Text(AppPaths.Project), StringComparison.Ordinal);
        var remainingPackage = Assert.Single(doc.Descendants("PackageReference"));
        Assert.Equal("Other.Package", remainingPackage.Attribute("Include")?.Value);
        Assert.Equal("1.0.0", remainingPackage.Attribute("Version")?.Value);
        Assert.Equal(
            [
                "../../App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj",
                "../../App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj",
                "../../App/codelists/src/Altinn.Codelists/Altinn.Codelists.csproj",
                "../../App/fileanalyzers/src/Altinn.FileAnalyzers/Altinn.FileAnalyzers.csproj",
            ],
            doc.Descendants("ProjectReference").Select(e => e.Attribute("Include")?.Value)
        );
    }

    [Fact]
    public async Task ProjectFrameworkConvertsTheFiksClientAndPullRequestBuilds()
    {
        var ready = new StudioProjects.Ready(
            "/studio",
            [
                new("Altinn.App.Core", "/studio/Core.csproj", "../../Core.csproj"),
                new("Altinn.App.Api", "/studio/Api.csproj", "../../Api.csproj"),
                new("Altinn.App.Clients.Fiks", "/studio/Fiks.csproj", "../../Fiks.csproj"),
            ]
        );
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Project,
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Altinn.App.Api.Experimental" Version="8.12.15-pr.1" />
                    <PackageReference Include="Altinn.App.Core.Experimental" Version="8.12.15-pr.1" />
                    <PackageReference Include="Altinn.App.Clients.Fiks" Version="8.12.19" />
                  </ItemGroup>
                </Project>
                """
            );

        var run = await UpgradeRun.Of(app, new ProjectFramework(ready));

        var doc = XDocument.Parse(run.Text(AppPaths.Project));
        Assert.Empty(doc.Descendants("PackageReference"));
        Assert.Equal(
            ["../../Core.csproj", "../../Api.csproj", "../../Fiks.csproj"],
            doc.Descendants("ProjectReference").Select(e => e.Attribute("Include")?.Value)
        );
    }

    [Fact]
    public async Task ProjectFrameworkMissingSourceProjectPreservesFrameworkAndReferences()
    {
        var ready = new StudioProjects.Ready(
            "/studio",
            [
                new(
                    "Altinn.App.Core",
                    "/studio/src/App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj",
                    "../../App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj"
                ),
                new("Altinn.App.Api", "/studio/src/App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj", null),
            ]
        );
        const string original = """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="9.0.0-preview.7" />
                <PackageReference Include="Altinn.App.Core" Version="9.0.0-preview.7" />
                <PackageReference Include="Other.Package" Version="1.0.0" />
              </ItemGroup>
            </Project>
            """;

        var run = await UpgradeRun.Of(
            TestApp.Empty().WithFile(AppPaths.Project, original),
            new ProjectFramework(ready)
        );

        Assert.Equal(original, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Failed, run.Step(FrameworkId).Status);
        var finding = Assert.Single(run.Step(FrameworkId).Findings);
        Assert.Equal((FindingKind.Failed, "project.sourceProjectMissing"), (finding.Kind, finding.Code));
        Assert.Contains("Altinn.App.Api.csproj", finding.Message, StringComparison.Ordinal);
        Assert.Contains("Cannot convert Altinn.App.Api safely.", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProjectFrameworkIgnoresMissingProjectsForUnreferencedOptionalPackages()
    {
        var ready = new StudioProjects.Ready(
            "/studio",
            [
                new(
                    "Altinn.App.Core",
                    "/studio/src/App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj",
                    "../../App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj"
                ),
                new(
                    "Altinn.App.Api",
                    "/studio/src/App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj",
                    "../../App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj"
                ),
                new("Altinn.Codelists", "/studio/src/App/codelists/src/Altinn.Codelists/Altinn.Codelists.csproj", null),
                new(
                    "Altinn.FileAnalyzers",
                    "/studio/src/App/fileanalyzers/src/Altinn.FileAnalyzers/Altinn.FileAnalyzers.csproj",
                    null
                ),
            ]
        );
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Project,
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Altinn.App.Api" Version="8.11.3" />
                  </ItemGroup>
                </Project>
                """
            );

        var run = await UpgradeRun.Of(app, new ProjectFramework(ready));

        Assert.Equal(StepStatus.Completed, run.Step(FrameworkId).Status);
        var doc = XDocument.Parse(run.Text(AppPaths.Project));
        Assert.Empty(doc.Descendants("PackageReference"));
        Assert.Equal(
            "../../App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj",
            Assert.Single(doc.Descendants("ProjectReference")).Attribute("Include")?.Value
        );
    }

    [Fact]
    public async Task ProjectFrameworkConvertsRemainingPackageWhenAnotherIsAlreadyAProjectReference()
    {
        var ready = new StudioProjects.Ready(
            "/studio",
            [
                new(
                    "Altinn.App.Core",
                    "/studio/src/App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj",
                    "../../App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj"
                ),
                new(
                    "Altinn.App.Api",
                    "/studio/src/App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj",
                    "../../App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj"
                ),
            ]
        );
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Project,
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../../App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj" />
                    <PackageReference Include="Altinn.App.Api" Version="8.11.3" />
                  </ItemGroup>
                </Project>
                """
            );

        var run = await UpgradeRun.Of(app, new ProjectFramework(ready));

        Assert.Equal(StepStatus.Completed, run.Step(FrameworkId).Status);
        var doc = XDocument.Parse(run.Text(AppPaths.Project));
        Assert.Empty(doc.Descendants("PackageReference"));
        Assert.Equal(
            [
                "../../App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj",
                "../../App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj",
            ],
            doc.Descendants("ProjectReference").Select(e => e.Attribute("Include")?.Value)
        );
    }

    [Fact]
    public async Task SchemaRefsWithoutPackageVersionWarnsWithoutNeedingV9Packages()
    {
        const string json = """{"$schema":"https://altinncdn.no/schemas/json/layout/layout.schema.v1.json"}""";
        var app = TestApp.Empty().WithFile("App/ui/layouts/page.json", json);

        var run = await UpgradeRun.Of(app, new SchemaRefs(usePackageVersion: false));

        var warning = Assert.Single(run.Step("app.schemaRefs").Findings);
        Assert.Equal(("schema.noVersion", FindingKind.Warning), (warning.Code, warning.Kind));
        Assert.Equal(json, run.Text("App/ui/layouts/page.json"));
    }

    [Fact]
    public void StudioProjectsModeOmitsPackageVersionMigrationsAndNeverNeedsV9Packages()
    {
        var upgrade = UpgradeWithStudioProjects(_root.FullName);
        var migrations = upgrade.Migrations();
        var graph = MigrationGraph.Build(migrations);
        var ids = migrations.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);

        Assert.DoesNotContain("project.packagesForV9", ids);
        Assert.DoesNotContain("project.packageFloors", ids);
        Assert.Contains("project.framework", ids);
        Assert.Contains("project.dockerfile", ids);
        Assert.Contains("project.dependentProjects", ids);
        Assert.Contains("project.assemblyName", ids);
        Assert.Contains("project.swashbuckle", ids);
        Assert.Contains("project.loggingDebug", ids);
        Assert.Contains("project.implicitUsings", ids);
        Assert.Contains("app.schemaRefs", ids);

        Assert.DoesNotContain(V9Packages.Value, graph.Migrations.SelectMany(m => m.Needs));
    }

    [Fact]
    public void VerifyInStudioProjectsModeAllowsConvertedProjectReferencesAndStillCatchesUnreadableProject()
    {
        static AppDescription Describe(string? project)
        {
            var app = TestApp.Empty();
            if (project is not null)
                app = app.WithFile(AppPaths.Project, project);
            return UpgradeRun.Snapshot(app).Description;
        }

        var before = Describe(
            """
            <Project>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.11.3" />
                <PackageReference Include="Altinn.App.Core" Version="8.11.3" />
              </ItemGroup>
            </Project>
            """
        );
        var converted = Describe(
            """
            <Project>
              <ItemGroup>
                <ProjectReference Include="../../App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj" />
                <ProjectReference Include="../../App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj" />
              </ItemGroup>
            </Project>
            """
        );
        var upgrade = UpgradeWithStudioProjects(_root.FullName);

        Assert.Null(upgrade.VerifyProject(before, converted));
        Assert.Equal("project.unreadable", upgrade.VerifyProject(before, Describe(null))?.Code);
        Assert.Equal("project.unreadable", upgrade.VerifyProject(before, Describe("<Project>"))?.Code);
    }

    [Fact]
    public async Task EnginePlanConvertsReferencesMovesFrameworkUpdatesCompanionsAndIsIdempotent()
    {
        var studioRoot = Path.Combine(_root.FullName, "studio");
        WriteStudioSourceProjects("studio", "Altinn.App.Api", "Altinn.App.Core");
        var appRoot = WriteConvertibleApp(
            "studio/src/test/apps/sample",
            """<PackageReference Include="Swashbuckle.AspNetCore" Version="6.5.0" />"""
        );
        var token = TestContext.Current.CancellationToken;

        var plan = await new UpgradeEngine().Plan(
            new UpgradeRequest(appRoot, UpgradeWithStudioProjects(studioRoot)),
            token: token
        );

        Assert.Equal(UpgradeOutcome.Completed, plan.Outcome);
        Assert.True(plan.CanApply);
        var frameworkStep = plan.Steps.Single(s => s.Id == FrameworkId);
        Assert.Equal(
            ["project.sourceReferences", "project.frameworkMoved"],
            frameworkStep.Findings.Select(f => f.Code)
        );
        var schemaStep = plan.Steps.Single(s => s.Id == "app.schemaRefs");
        Assert.Equal("schema.noVersion", Assert.Single(schemaStep.Findings).Code);

        plan.Apply(token: token);

        var project = XDocument.Load(Path.Combine(appRoot, "App", "App.csproj"));
        Assert.Equal("net11.0", project.Descendants("TargetFramework").Single().Value);
        Assert.Empty(project.Descendants("PackageReference"));
        Assert.Equal(2, project.Descendants("ProjectReference").Count());
        Assert.Contains(
            "sdk:11.0-alpine",
            await File.ReadAllTextAsync(Path.Combine(appRoot, "Dockerfile"), token),
            StringComparison.Ordinal
        );
        var testProject = XDocument.Load(Path.Combine(appRoot, "Tests", "Tests.csproj"));
        Assert.Equal("net11.0", testProject.Descendants("TargetFramework").Single().Value);

        // Running again on the converted app changes nothing.
        var second = await new UpgradeEngine().Plan(
            new UpgradeRequest(appRoot, UpgradeWithStudioProjects(studioRoot)),
            token: token
        );
        Assert.Equal(UpgradeOutcome.Completed, second.Outcome);
        Assert.Empty(second.Changes);
    }

    [Theory]
    [InlineData(null, "project.studioRootRequired")]
    [InlineData("   ", "project.studioRootRequired")]
    [InlineData("missing-app", "project.studioRootMissingApp")]
    [InlineData("other-studio", "project.outsideStudioRoot")]
    public async Task EnginePlanInvalidStudioRootFailsAndPreservesEveryFile(string? rootKind, string expectedCode)
    {
        var appRoot = WriteConvertibleApp("app");
        string? studioRoot = rootKind switch
        {
            "missing-app" => Directory.CreateDirectory(Path.Combine(_root.FullName, "no-src-app")).FullName,
            "other-studio" => CreateOtherStudioRoot(),
            _ => rootKind,
        };
        var beforeProject = await File.ReadAllTextAsync(
            Path.Combine(appRoot, "App", "App.csproj"),
            TestContext.Current.CancellationToken
        );
        var beforeDockerfile = await File.ReadAllTextAsync(
            Path.Combine(appRoot, "Dockerfile"),
            TestContext.Current.CancellationToken
        );
        var beforeTests = await File.ReadAllTextAsync(
            Path.Combine(appRoot, "Tests", "Tests.csproj"),
            TestContext.Current.CancellationToken
        );

        var plan = await new UpgradeEngine().Plan(
            new UpgradeRequest(appRoot, UpgradeWithStudioProjects(studioRoot)),
            token: TestContext.Current.CancellationToken
        );

        Assert.Equal(UpgradeOutcome.Failed, plan.Outcome);
        Assert.False(plan.CanApply);
        Assert.Empty(plan.Changes);
        var failure = Assert.Single(plan.Steps.Single(s => s.Id == FrameworkId).Findings, f => f.Code == expectedCode);
        Assert.Equal(FindingKind.Failed, failure.Kind);
        Assert.Equal(AppPath.Parse(AppPaths.Project), Assert.Single(failure.Evidence).Path);
        Assert.Equal(
            beforeProject,
            await File.ReadAllTextAsync(
                Path.Combine(appRoot, "App", "App.csproj"),
                TestContext.Current.CancellationToken
            )
        );
        Assert.Equal(
            beforeDockerfile,
            await File.ReadAllTextAsync(Path.Combine(appRoot, "Dockerfile"), TestContext.Current.CancellationToken)
        );
        Assert.Equal(
            beforeTests,
            await File.ReadAllTextAsync(
                Path.Combine(appRoot, "Tests", "Tests.csproj"),
                TestContext.Current.CancellationToken
            )
        );

        string CreateOtherStudioRoot()
        {
            var other = Path.Combine(_root.FullName, "other-studio");
            Directory.CreateDirectory(Path.Combine(other, "src", "App"));
            return other;
        }
    }

    [Fact]
    public async Task EnginePlanMissingSourceProjectIdentifiesPackageAndLeavesAppUnchanged()
    {
        var studioRoot = Path.Combine(_root.FullName, "studio");
        WriteStudioSourceProjects("studio", "Altinn.App.Core");
        var appRoot = WriteConvertibleApp("studio/src/test/apps/sample");
        var beforeProject = await File.ReadAllTextAsync(
            Path.Combine(appRoot, "App", "App.csproj"),
            TestContext.Current.CancellationToken
        );

        var plan = await new UpgradeEngine().Plan(
            new UpgradeRequest(appRoot, UpgradeWithStudioProjects(studioRoot)),
            token: TestContext.Current.CancellationToken
        );

        Assert.Equal(UpgradeOutcome.Failed, plan.Outcome);
        Assert.False(plan.CanApply);
        Assert.Empty(plan.Changes);
        var failure = Assert.Single(
            plan.Steps.Single(s => s.Id == FrameworkId).Findings,
            f => f.Code == "project.sourceProjectMissing"
        );
        Assert.Contains("Altinn.App.Api.csproj", failure.Message, StringComparison.Ordinal);
        Assert.Contains("Cannot convert Altinn.App.Api safely.", failure.Message, StringComparison.Ordinal);
        Assert.Equal(
            beforeProject,
            await File.ReadAllTextAsync(
                Path.Combine(appRoot, "App", "App.csproj"),
                TestContext.Current.CancellationToken
            )
        );
    }

    [Fact]
    public async Task EnginePlanInheritedPackagesRefuseConversionAndPreserveAllFiles()
    {
        var studioRoot = Path.Combine(_root.FullName, "studio");
        WriteStudioSourceProjects("studio", "Altinn.App.Api", "Altinn.App.Core");
        var appRoot = WriteConvertibleApp("studio/src/test/apps/sample");
        WriteFile(
            "studio/src/test/apps/sample/App/Directory.Build.props",
            """<Project><ItemGroup><PackageReference Include="Altinn.App.Core" Version="9.0.0-preview.7" /></ItemGroup></Project>"""
        );

        var plan = await new UpgradeEngine().Plan(
            new UpgradeRequest(appRoot, UpgradeWithStudioProjects(studioRoot)),
            token: TestContext.Current.CancellationToken
        );

        Assert.Equal(UpgradeOutcome.Failed, plan.Outcome);
        Assert.False(plan.CanApply);
        Assert.Empty(plan.Changes);
        var frameworkFindings = plan.Steps.Single(s => s.Id == FrameworkId).Findings;
        var failure = Assert.Single(frameworkFindings, f => f.Code == "project.inheritedReferences");
        Assert.Equal(FindingKind.Failed, failure.Kind);
        Assert.Contains("Altinn.App package references remain", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(frameworkFindings, f => f.Code == "project.frameworkMoved");
    }

    [Fact]
    public async Task EnginePlanHonorsParentDirectoryBuildPropsProjectReferencesInRepoCheckout()
    {
        var studioRoot = Path.Combine(_root.FullName, "studio");
        Directory.CreateDirectory(Path.Combine(studioRoot, ".git"));
        WriteStudioSourceProjects("studio", "Altinn.App.Api", "Altinn.App.Core");
        WriteFile(
            "studio/src/test/apps/Directory.Build.props",
            """
            <Project>
              <ItemGroup>
                <ProjectReference Include="../../App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj" />
                <ProjectReference Include="../../App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj" />
              </ItemGroup>
            </Project>
            """
        );
        var appRoot = Path.Combine(studioRoot, "src", "test", "apps", "frontend-test");
        WriteFile(
            "studio/src/test/apps/frontend-test/App/App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
              <ItemGroup><Using Include="Altinn.App.Core.Features" /></ItemGroup>
            </Project>
            """
        );
        WriteFile(
            "studio/src/test/apps/frontend-test/App/Properties/launchSettings.json",
            """{"profiles":{"App":{"commandName":"Project","dotnetRunMessages":true}}}"""
        );
        WriteFile(
            "studio/src/test/apps/frontend-test/Dockerfile",
            "FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build\n"
        );
        WriteFile(
            "studio/src/test/apps/frontend-test/NuGet.Config",
            "<configuration><packageSources><clear /></packageSources></configuration>"
        );
        var token = TestContext.Current.CancellationToken;

        var plan = await new UpgradeEngine().Plan(new UpgradeRequest(appRoot, DefaultUpgrade()), token: token);

        Assert.Equal(UpgradeOutcome.Completed, plan.Outcome);
        Assert.True(plan.CanApply);
        var framework = plan.Steps.Single(s => s.Id == FrameworkId);
        Assert.Equal(StepStatus.Completed, framework.Status);
        Assert.Contains(framework.Findings, f => f.Code == "project.frameworkMoved");
    }
}
