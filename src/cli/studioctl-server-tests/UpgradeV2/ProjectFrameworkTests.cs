using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Studioctl.Tests.UpgradeV2;

public sealed class ProjectFrameworkTests
{
    private const string Id = "project.framework";
    private const string Target = "9.0.0-preview.12";

    private static PublishedPackages Published(string[] api, string[] core) =>
        new([Package("Altinn.App.Api", api), Package("Altinn.App.Core", core)]);

    private static PublishedPackage Package(string id, string[] versions) =>
        new(id, [.. versions.Select(version => new PublishedVersion(NuGetVersion.Parse(version), []))]);

    private static PublishedPackages DefaultPackages => Published([Target], [Target]);

    private static Task<UpgradeRun> Run(TestApp app, PublishedPackages? packages = null, bool useDefault = true) =>
        UpgradeRun.Of(
            UpgradeRun.Snapshot(app).Given(V9Packages.Value, useDefault ? packages ?? DefaultPackages : packages),
            new ProjectFramework()
        );

    private static Task<UpgradeRun> Run(string project, PublishedPackages? packages = null, bool useDefault = true) =>
        Run(TestApp.Empty().WithFile(AppPaths.Project, project), packages, useDefault);

    [Fact]
    public async Task MovesFrameworkAndAppLibraryPackagesWhileLeavingTheRestAsWritten()
    {
        var run = await Run(
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <!-- App packages -->
                <PackageReference Include="Altinn.App.Api" Version="8.11.3">
                  <CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>
                </PackageReference>
                <PackageReference Include="altinn.app.core" version="[8.11.3]" />
                <PackageReference Include="Other.Package" Version="1.0.0" />
              </ItemGroup>
            </Project>
            """
        );

        Assert.Equal(
            $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <Nullable>enable</Nullable>
                <NoWarn>$(NoWarn);1591;1998</NoWarn>
              </PropertyGroup>
              <ItemGroup>
                <!-- App packages -->
                <PackageReference Include="Altinn.App.Api" Version="{Target}">
                  <CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>
                </PackageReference>
                <PackageReference Include="altinn.app.core" version="{Target}" />
                <PackageReference Include="Other.Package" Version="1.0.0" />
              </ItemGroup>
            </Project>
            """,
            run.Text(AppPaths.Project)
        );
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal([AppPath.Parse(AppPaths.Project)], step.ChangedFiles);
        Assert.All(step.Findings, finding => Assert.Equal(FindingKind.Changed, finding.Kind));
        Assert.Equal(
            ["project.packageFloor", "project.packageFloor", "project.frameworkMoved"],
            step.Findings.Select(finding => finding.Code)
        );
    }

    [Theory]
    [InlineData("net10.0-windows", "net11.0-windows")]
    [InlineData("net10.0", "net11.0")]
    public async Task PreservesPlatformSuffixWhenMovingFramework(string current, string expected)
    {
        var run = await Run(
            $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>{current}</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="Altinn.App.Api" Version="8.11.3" /></ItemGroup>
            </Project>
            """
        );

        Assert.Contains($"<TargetFramework>{expected}</TargetFramework>", run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
    }

    [Fact]
    public async Task PreservesNewerVersionsAndExactPinsAtOrAboveTarget()
    {
        var run = await Run(
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="[9.0.0-preview.12]" />
                <PackageReference Include="Altinn.App.Core" Version="9.0.0-preview.14" />
              </ItemGroup>
            </Project>
            """
        );

        Assert.Contains("Include=\"Altinn.App.Api\" Version=\"[9.0.0-preview.12]\"", run.Text(AppPaths.Project));
        Assert.Contains("Include=\"Altinn.App.Core\" Version=\"9.0.0-preview.14\"", run.Text(AppPaths.Project));
        Assert.Contains("<TargetFramework>net11.0</TargetFramework>", run.Text(AppPaths.Project));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((FindingKind.Changed, "project.frameworkMoved"), (finding.Kind, finding.Code));
    }

    [Fact]
    public async Task AlreadyUpgradedProjectIsLeftAlone()
    {
        const string project = $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <NoWarn>$(NoWarn);1591;1998</NoWarn>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{Target}" />
                <PackageReference Include="Altinn.App.Core" Version="{Target}" />
              </ItemGroup>
            </Project>
            """;

        var run = await Run(project);

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Empty(run.Step(Id).ChangedFiles);
        Assert.Empty(run.Step(Id).Findings);
    }

    [Theory]
    [InlineData("", "<NoWarn>$(NoWarn);1591;1998</NoWarn>")]
    [InlineData("<NoWarn>$(NoWarn);1591</NoWarn>", "<NoWarn>$(NoWarn);1591;1998</NoWarn>")]
    [InlineData("<NoWarn>$(NoWarn);1998;8981</NoWarn>", "<NoWarn>$(NoWarn);1998;8981;1591</NoWarn>")]
    [InlineData(
        "<NoWarn Condition=\"'$(Configuration)' == 'Release'\">$(NoWarn);1591</NoWarn>",
        "<NoWarn Condition=\"'$(Configuration)' == 'Release'\">$(NoWarn);1591;1998</NoWarn>"
    )]
    public async Task SuppressesUpgradeCompilerWarningsWithoutReportingAFinding(string before, string expected)
    {
        var run = await Run(
            $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                {before}
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{Target}" />
                <PackageReference Include="Altinn.App.Core" Version="{Target}" />
              </ItemGroup>
            </Project>
            """
        );

        Assert.Contains(expected, run.Text(AppPaths.Project), StringComparison.Ordinal);
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal([AppPath.Parse(AppPaths.Project)], step.ChangedFiles);
        Assert.Empty(step.Findings);
    }

    [Fact]
    public async Task LeavesMultipleNoWarnPropertiesAlone()
    {
        const string project = $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <NoWarn>$(NoWarn);1591</NoWarn>
              </PropertyGroup>
              <PropertyGroup>
                <NoWarn>$(NoWarn);IDE0290</NoWarn>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{Target}" />
              </ItemGroup>
            </Project>
            """;

        var run = await Run(project);

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Empty(run.Step(Id).ChangedFiles);
    }

    [Fact]
    public async Task ProjectReferencedAppMovesFrameworkWithoutNeedingPackageTarget()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Project,
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                </Project>
                """
            )
            .WithFile(
                AppPaths.App + "/" + AppPaths.BuildPropsName,
                """
                <Project>
                  <ItemGroup>
                    <ProjectReference Include="../src/Altinn.App.Api/Altinn.App.Api.csproj" />
                  </ItemGroup>
                </Project>
                """
            );

        var run = await Run(app, packages: null, useDefault: false);

        Assert.Contains("<TargetFramework>net11.0</TargetFramework>", run.Text(AppPaths.Project));
        Assert.DoesNotContain("NoWarn", run.Text(AppPaths.Project), StringComparison.Ordinal);
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((FindingKind.Changed, "project.frameworkMoved"), (finding.Kind, finding.Code));
    }

    [Theory]
    [InlineData(
        "<Project><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.3\" /></ItemGroup></Project>"
    )]
    [InlineData(
        "<Project><PropertyGroup><TargetFrameworks>net10.0;net11.0</TargetFrameworks></PropertyGroup><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.3\" /></ItemGroup></Project>"
    )]
    [InlineData(
        "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework><TargetFramework>net11.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.3\" /></ItemGroup></Project>"
    )]
    [InlineData(
        "<Project><PropertyGroup Condition=\"'$(Configuration)' == 'Debug'\"><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.3\" /></ItemGroup></Project>"
    )]
    [InlineData(
        "<Project><PropertyGroup><TargetFramework Condition=\"'$(Configuration)' == 'Debug'\">net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.3\" /></ItemGroup></Project>"
    )]
    [InlineData(
        "<Project><TargetFramework>net10.0</TargetFramework><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.3\" /></ItemGroup></Project>"
    )]
    [InlineData(
        "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.3\" /></ItemGroup><Import Project=\"custom.props\" /></Project>"
    )]
    [InlineData(
        "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework><DirectoryBuildPropsPath>custom.props</DirectoryBuildPropsPath></PropertyGroup><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.3\" /></ItemGroup></Project>"
    )]
    public async Task RefusesUnsupportedFrameworkDeclarations(string project)
    {
        var run = await Run(project);

        Assert.Equal(project, run.Text(AppPaths.Project));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Manual, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal((FindingKind.Manual, "project.frameworkDeclaration"), (finding.Kind, finding.Code));
    }

    [Theory]
    [InlineData(
        AppPaths.BuildPropsName,
        "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>"
    )]
    [InlineData(
        AppPaths.BuildTargetsName,
        "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>"
    )]
    [InlineData(AppPaths.App + "/" + AppPaths.BuildPropsName, "<Project><Import Project=\"custom.props\" /></Project>")]
    public async Task RefusesImportedFrameworkSetup(string importPath, string importXml)
    {
        const string project =
            "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.3\" /></ItemGroup></Project>";
        var app = TestApp.Empty().WithFile(AppPaths.Project, project).WithFile(importPath, importXml);

        var run = await Run(app);

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Manual, run.Step(Id).Status);
        Assert.Equal("project.frameworkDeclaration", Assert.Single(run.Step(Id).Findings).Code);
    }

    [Fact]
    public async Task NearestBuildPropsWithoutFrameworkSettingsAllowsUpgradeEvenWhenRootSetsOne()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Project,
                "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.3\" /></ItemGroup></Project>"
            )
            .WithFile(
                AppPaths.App + "/" + AppPaths.BuildPropsName,
                "<Project><PropertyGroup><Nullable>enable</Nullable></PropertyGroup></Project>"
            )
            .WithFile(
                AppPaths.BuildPropsName,
                "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>"
            );

        var run = await Run(app);

        Assert.Contains("<TargetFramework>net11.0</TargetFramework>", run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
    }

    [Theory]
    [InlineData("$(AppTargetFramework)", "project.nonliteralFramework")]
    [InlineData("netstandard2.1", "project.nonliteralFramework")]
    [InlineData("net12.0", "project.newerFramework")]
    public async Task RefusesNonliteralOrNewerFramework(string framework, string expectedCode)
    {
        var project =
            $"<Project><PropertyGroup><TargetFramework>{framework}</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.3\" /></ItemGroup></Project>";

        var run = await Run(project);

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Manual, run.Step(Id).Status);
        Assert.Equal(expectedCode, Assert.Single(run.Step(Id).Findings).Code);
    }

    [Theory]
    [InlineData(
        "<PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.3\" /><ProjectReference Include=\"../src/Altinn.App.Core/Altinn.App.Core.csproj\" />",
        "project.mixedReferences"
    )]
    [InlineData(
        "<ProjectReference Include=\"../src/Altinn.App.Api/Altinn.App.Api.csproj\" Condition=\"'$(Local)' == 'true'\" />",
        "project.conditionalReferences"
    )]
    [InlineData(
        "<PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.3\" VersionOverride=\"8.11.3\" />",
        "project.uneditableVersion"
    )]
    [InlineData(
        "<PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.3\" /><PackageReference Include=\"Altinn.App.Api\" Version=\"8.12.0\" />",
        "project.uneditableVersion"
    )]
    [InlineData("<PackageReference Include=\"Altinn.App.Api\" Version=\"9.*\" />", "project.ambiguousVersions")]
    [InlineData("<PackageReference Include=\"Altinn.App.Api\" Version=\"8.*\" />", "project.ambiguousVersions")]
    [InlineData(
        "<PackageReference Include=\"Altinn.App.Api\" Version=\"[9.0.0-preview.7,9.0.0-preview.10)\" />",
        "project.ambiguousVersions"
    )]
    public async Task RefusesUnsupportedReferenceShapes(string items, string expectedCode)
    {
        var project =
            $"<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup>{items}</ItemGroup></Project>";

        var run = await Run(project);

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Manual, run.Step(Id).Status);
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((FindingKind.Manual, expectedCode), (finding.Kind, finding.Code));
    }

    [Theory]
    [InlineData("8.11.3", false)]
    [InlineData("9.0.0-preview.7", false)]
    [InlineData("9.*", false)]
    [InlineData("$(CoreVersion)", false)]
    [InlineData("9.0.0-preview.10", true)]
    public async Task InheritedAppLibraryVersionsMustBeExactV9AtOrAboveMinimum(string inheritedVersion, bool allowed)
    {
        const string project =
            "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.3\" /></ItemGroup></Project>";
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Project, project)
            .WithFile(
                AppPaths.BuildPropsName,
                $"<Project><ItemGroup><PackageReference Include=\"Altinn.App.Core\" Version=\"{inheritedVersion}\" /></ItemGroup></Project>"
            );

        var run = await Run(app);

        if (allowed)
        {
            Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
            Assert.Contains($"Version=\"{Target}\"", run.Text(AppPaths.Project));
        }
        else
        {
            Assert.Equal(project, run.Text(AppPaths.Project));
            Assert.Equal(StepStatus.Manual, run.Step(Id).Status);
            Assert.Equal("project.inheritedVersions", Assert.Single(run.Step(Id).Findings).Code);
        }
    }

    [Fact]
    public async Task FailsWithoutChangingProjectWhenAppLibraryPackagesAreNotKnown()
    {
        const string project =
            "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.3\" /></ItemGroup></Project>";

        var run = await Run(
            project,
            packages: new PublishedPackages([Package("Altinn.App.Api", [Target])]),
            useDefault: false
        );

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Failed, run.Step(Id).Status);
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((FindingKind.Failed, "project.packageSearchFailed"), (finding.Kind, finding.Code));
    }

    [Fact]
    public async Task FailsWithoutChangingProjectWhenSourcesHaveNoCompatibleV9Target()
    {
        const string project =
            "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.3\" /></ItemGroup></Project>";

        var run = await Run(
            project,
            packages: Published(["8.12.0", "9.0.0-preview.9"], ["8.12.0", "9.0.0-preview.9"]),
            useDefault: false
        );

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Failed, run.Step(Id).Status);
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((FindingKind.Failed, "project.noCompatibleTarget"), (finding.Kind, finding.Code));
    }

    [Fact]
    public async Task AnAppWithoutAProjectFileIsNotUpgraded()
    {
        var run = await Run(TestApp.Empty());

        Assert.Equal(StepStatus.Failed, run.Step(Id).Status);
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("checkout.missingProject", FindingKind.Failed), (finding.Code, finding.Kind));
    }

    [Theory]
    [InlineData("<Project />")]
    [InlineData(
        "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>"
    )]
    [InlineData(
        "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"Altinn.App.Core\" Version=\"8.11.3\" /></ItemGroup></Project>"
    )]
    [InlineData(
        "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"Altinn.App.Api.Experimental\" Version=\"8.11.3-pr.1\" /><PackageReference Include=\"Altinn.App.Core.Experimental\" Version=\"8.11.3-pr.1\" /></ItemGroup></Project>"
    )]
    [InlineData(
        "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"Custom.Wrapper.AltinnApps\" Version=\"1.0.0\" /></ItemGroup></Project>"
    )]
    public async Task FailsWhenProjectHasNoDirectAltinnAppApiReference(string project)
    {
        var run = await Run(project);

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Failed, run.Step(Id).Status);
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((FindingKind.Failed, "project.unsupportedSource"), (finding.Kind, finding.Code));
        Assert.Equal(AppPath.Parse(AppPaths.Project), Assert.Single(finding.Evidence).Path);
    }

    [Theory]
    [InlineData("4.2.0")]
    [InlineData("5.0.0")]
    [InlineData("6.0.0")]
    [InlineData("7.5.0")]
    [InlineData("10.0.0")]
    [InlineData("[7.0,8.0)")]
    [InlineData("[8.0,9.0]")]
    [InlineData("[8.0,10.0)")]
    [InlineData("[8.0,9.0.0-preview.2)")]
    [InlineData(" [8.0,10.0) ")]
    [InlineData("[8.0,)")]
    [InlineData("(,9.0)")]
    [InlineData("[8.*,10)")]
    [InlineData("8.5.0.1")]
    [InlineData("$(Version)")]
    public async Task FailsWhenApiVersionDoesNotTargetV8OrV9(string apiVersion)
    {
        var project = $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{apiVersion}" />
              </ItemGroup>
            </Project>
            """;

        var run = await Run(project);

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Failed, run.Step(Id).Status);
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((FindingKind.Failed, "project.unsupportedSource"), (finding.Kind, finding.Code));
        Assert.Contains("8.x", finding.Message, StringComparison.Ordinal);
        Assert.Contains("9.x", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("8.11.3", "7.5.0")]
    [InlineData("8.11.3", "9.0.0")]
    [InlineData("9.0.0", "8.11.3")]
    [InlineData("10.0.0", "10.0.0")]
    [InlineData("[9,11)", "9.*")]
    [InlineData("9.*", "[9,10]")]
    public async Task FailsWhenApiAndCoreHaveMixedOrUnsupportedMajorVersions(string apiVersion, string coreVersion)
    {
        var project = $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{apiVersion}" />
                <PackageReference Include="altinn.app.core" Version="{coreVersion}" />
              </ItemGroup>
            </Project>
            """;

        var run = await Run(project);

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Failed, run.Step(Id).Status);
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((FindingKind.Failed, "project.unsupportedSource"), (finding.Kind, finding.Code));
    }

    [Theory]
    [InlineData("[8.11.3]")]
    [InlineData(" [ 08.11.3.0 ] ")]
    [InlineData("8.11")]
    [InlineData("8.11.3")]
    [InlineData("9.0.0-preview.7")]
    [InlineData("[9.0.0-preview.7]")]
    [InlineData("9.0-preview.8")]
    [InlineData("9.0.0.0-preview.8")]
    public async Task AcceptsSupportedExactV8AndV9Versions(string version)
    {
        var project = $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{version}" />
                <PackageReference Include="Altinn.App.Core" Version="{version}" />
              </ItemGroup>
            </Project>
            """;

        var run = await Run(project);

        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Contains($"Version=\"{Target}\"", run.Text(AppPaths.Project), StringComparison.Ordinal);
        Assert.Contains("<TargetFramework>net11.0</TargetFramework>", run.Text(AppPaths.Project));
    }

    [Theory]
    [InlineData("[8.5,8.99]")]
    [InlineData("[8.0,9.0)")]
    [InlineData("[8.0,9.0.0-0)")]
    [InlineData("8.*")]
    [InlineData("9.*")]
    [InlineData("[9.0,10.0)")]
    public async Task ConventionalSingleMajorRangesAreNotRefusedAsUnsupportedSource(string version)
    {
        var project = $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{version}" />
                <PackageReference Include="Altinn.App.Core" Version="{version}" />
              </ItemGroup>
            </Project>
            """;

        var run = await Run(project);

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Manual, run.Step(Id).Status);
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((FindingKind.Manual, "project.ambiguousVersions"), (finding.Kind, finding.Code));
    }

    [Fact]
    public async Task ResolvedPropertyOrCentralPackageVersionReportsUneditableVersionAsManual()
    {
        const string propertyProject = """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
                <AppVersion>8.11.3</AppVersion>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="$(AppVersion)" />
              </ItemGroup>
            </Project>
            """;
        var propertyRun = await Run(propertyProject);

        Assert.Equal(propertyProject, propertyRun.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Manual, propertyRun.Step(Id).Status);
        Assert.Equal("project.uneditableVersion", Assert.Single(propertyRun.Step(Id).Findings).Code);

        const string centralProject = """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="Altinn.App.Api" /></ItemGroup>
            </Project>
            """;
        var centralApp = TestApp
            .Empty()
            .WithFile(
                AppPaths.PackagesPropsName,
                """
                <Project>
                  <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
                  <ItemGroup><PackageVersion Include="Altinn.App.Api" Version="8.11.3" /></ItemGroup>
                </Project>
                """
            )
            .WithFile(AppPaths.Project, centralProject);
        var centralRun = await Run(centralApp);

        Assert.Equal(centralProject, centralRun.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Manual, centralRun.Step(Id).Status);
        Assert.Equal("project.uneditableVersion", Assert.Single(centralRun.Step(Id).Findings).Code);
    }

    [Theory]
    [InlineData("8.11.3", true)]
    [InlineData("8.*", false)]
    [InlineData("7.0.0", false)]
    [InlineData("$(Unknown)", false)]
    public async Task CentralVersionRequiresAnExactV8PinToReportUneditableInsteadOfUnsupported(
        string version,
        bool exactV8
    )
    {
        const string project = """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="Altinn.App.Api" /></ItemGroup>
            </Project>
            """;
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.PackagesPropsName,
                $"""
                <Project>
                  <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
                  <ItemGroup><PackageVersion Include="Altinn.App.Api" Version="{version}" /></ItemGroup>
                </Project>
                """
            )
            .WithFile(AppPaths.Project, project);

        var run = await Run(app);

        Assert.Equal(project, run.Text(AppPaths.Project));
        var finding = Assert.Single(run.Step(Id).Findings);
        if (exactV8)
        {
            Assert.Equal(StepStatus.Manual, run.Step(Id).Status);
            Assert.Equal((FindingKind.Manual, "project.uneditableVersion"), (finding.Kind, finding.Code));
        }
        else
        {
            Assert.Equal(StepStatus.Failed, run.Step(Id).Status);
            Assert.Equal((FindingKind.Failed, "project.unsupportedSource"), (finding.Kind, finding.Code));
        }
    }

    [Theory]
    [InlineData(
        "<ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"9.0.0-preview.8\" Condition=\"'$(Configuration)' == 'Debug'\" /><PackageReference Include=\"Altinn.App.Api\" Version=\"9.0.0-preview.9\" Condition=\"'$(Configuration)' == 'Release'\" /></ItemGroup>"
    )]
    [InlineData(
        "<ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.3\" Condition=\"'$(Configuration)' == 'Debug'\" /></ItemGroup>"
    )]
    [InlineData("<ItemGroup><PackageReference Include=\"Altinn.App.Api\" /></ItemGroup>")]
    [InlineData("<ItemGroup><PackageReference Remove=\"Altinn.App.Api\" /></ItemGroup>")]
    public async Task FailsWhenApiReferenceIsConditionalRemovedOrHasNoResolvableVersion(string itemGroup)
    {
        var project = $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              {itemGroup}
            </Project>
            """;

        var run = await Run(project);

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Failed, run.Step(Id).Status);
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((FindingKind.Failed, "project.unsupportedSource"), (finding.Kind, finding.Code));
    }

    [Fact]
    public async Task AcceptsDirectProjectReferencesAndApiOnlyReference()
    {
        var projectRefRun = await Run(
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="../../../src/Altinn.App.Api/Altinn.App.Api.csproj" />
                <ProjectReference Include="../../../src/Altinn.App.Core/Altinn.App.Core.csproj" />
              </ItemGroup>
            </Project>
            """,
            packages: null,
            useDefault: false
        );

        Assert.Equal(StepStatus.Completed, projectRefRun.Step(Id).Status);
        Assert.Contains("<TargetFramework>net11.0</TargetFramework>", projectRefRun.Text(AppPaths.Project));

        var apiOnlyRun = await Run(
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="Altinn.App.Api" Version="[8.11.3]" /></ItemGroup>
            </Project>
            """
        );

        Assert.Equal(StepStatus.Completed, apiOnlyRun.Step(Id).Status);
        Assert.Contains($"Version=\"{Target}\"", apiOnlyRun.Text(AppPaths.Project), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RefusesConditionalProjectReferenceItemGroupAndInheritedMixedReferences()
    {
        const string conditionalGroup = """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup Condition="'$(UseLocalAltinn)' == 'true'">
                <ProjectReference Include="../Library/Altinn.App.Api.csproj" />
              </ItemGroup>
            </Project>
            """;
        var conditionalRun = await Run(conditionalGroup, packages: null, useDefault: false);

        Assert.Equal(conditionalGroup, conditionalRun.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Manual, conditionalRun.Step(Id).Status);
        Assert.Equal("project.conditionalReferences", Assert.Single(conditionalRun.Step(Id).Findings).Code);

        const string localPackageProject = """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="Altinn.App.Api" Version="9.0.0-preview.8" /></ItemGroup>
            </Project>
            """;
        var inheritedMixed = TestApp
            .Empty()
            .WithFile(AppPaths.Project, localPackageProject)
            .WithFile(
                AppPaths.BuildPropsName,
                """<Project><ItemGroup><ProjectReference Include="../Library/Altinn.App.Core.csproj" /></ItemGroup></Project>"""
            );
        var mixedRun = await Run(inheritedMixed, packages: null, useDefault: false);

        Assert.Equal(localPackageProject, mixedRun.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Manual, mixedRun.Step(Id).Status);
        Assert.Equal("project.mixedReferences", Assert.Single(mixedRun.Step(Id).Findings).Code);
    }
}
