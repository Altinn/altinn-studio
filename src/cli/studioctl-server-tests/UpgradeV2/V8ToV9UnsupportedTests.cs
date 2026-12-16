using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Studioctl.Tests.UpgradeV2;

public sealed class V8ToV9UnsupportedTests
{
    private static AppDescription Describe(TestApp app) => UpgradeRun.Snapshot(app).Description;

    private static AppDescription Describe(string project, string? buildProps = null, string? packagesProps = null)
    {
        var app = TestApp.Empty().WithFile(AppPaths.Project, project);
        if (buildProps is not null)
            app = app.WithFile(AppPaths.BuildPropsName, buildProps);
        if (packagesProps is not null)
            app = app.WithFile(AppPaths.PackagesPropsName, packagesProps);
        return Describe(app);
    }

    private static AppDescription Packages(
        string apiVersion,
        string? coreVersion = null,
        string corePackageName = "Altinn.App.Core"
    )
    {
        var coreReference = coreVersion is null
            ? ""
            : $"""<PackageReference Include="{corePackageName}" Version="{coreVersion}" />""";
        return Describe(
            $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{apiVersion}" />
                {coreReference}
              </ItemGroup>
            </Project>
            """
        );
    }

    private static V8ToV9Upgrade UpgradeWithoutSdkCheck(V9ProjectMode? projectMode = null) =>
        new((_, minimum, _) => Task.FromResult<DotnetSdk>(new DotnetSdk.Compatible(minimum)), projectMode);

    [Theory]
    [InlineData("[8.11.3]")]
    [InlineData(" [ 08.11.3.0 ] ")]
    [InlineData("8.11")]
    [InlineData("[8.5,8.99]")]
    [InlineData("[8.0,9.0)")]
    [InlineData("[8.0,9.0.0-0)")]
    [InlineData("8.*")]
    [InlineData("8.11.3")]
    [InlineData("9.0.0")]
    [InlineData("9.*")]
    [InlineData("[9.1.2]")]
    [InlineData("[9.0,10.0)")]
    [InlineData("9.0.0-preview.8")]
    [InlineData("[9.0.0-preview.9]")]
    [InlineData("9.0-preview.8")]
    [InlineData("9.0.0.0-preview.8")]
    [InlineData("[9.0.0-preview.7,9.0.0-preview.10)")]
    public void AcceptsV8AndV9AppsAcrossSupportedNuGetVersionSyntaxes(string version)
    {
        var upgrade = new V8ToV9Upgrade();

        Assert.Null(upgrade.Unsupported(Packages(version, coreVersion: version)));
        Assert.Null(upgrade.Unsupported(Packages(version)));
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
    public void RejectsApiVersionsOutsideV8AndV9(string apiVersion)
    {
        var finding = new V8ToV9Upgrade().Unsupported(Packages(apiVersion));

        Assert.NotNull(finding);
        Assert.Equal((FindingKind.Failed, "project.unsupportedSource"), (finding.Kind, finding.Code));
        Assert.Equal(AppPath.Parse(AppPaths.Project), Assert.Single(finding.Evidence).Path);
        Assert.Contains("8.x", finding.Message, StringComparison.Ordinal);
        Assert.Contains("9.x", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("8.11.3", "7.5.0")]
    [InlineData("8.11.3", "9.0.0")]
    [InlineData("8.8.0", "9.0.0")]
    [InlineData("9.0.0", "8.11.3")]
    [InlineData("9.0.0", "8.8.0")]
    [InlineData("10.0.0", "10.0.0")]
    [InlineData("[9,11)", "9.*")]
    [InlineData("9.*", "[9,10]")]
    public void RejectsMixedOrUnsupportedMajorVersionsBetweenApiAndCore(string apiVersion, string coreVersion)
    {
        var finding = new V8ToV9Upgrade().Unsupported(
            Packages(apiVersion, coreVersion, corePackageName: "altinn.app.core")
        );

        Assert.NotNull(finding);
        Assert.Equal((FindingKind.Failed, "project.unsupportedSource"), (finding.Kind, finding.Code));
        Assert.Equal(AppPath.Parse(AppPaths.Project), Assert.Single(finding.Evidence).Path);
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
    public void RejectsProjectsWithoutADirectAltinnAppApiReference(string project)
    {
        var finding = new V8ToV9Upgrade().Unsupported(Describe(project));

        Assert.NotNull(finding);
        Assert.Equal((FindingKind.Failed, "project.unsupportedSource"), (finding.Kind, finding.Code));
        Assert.Equal(AppPath.Parse(AppPaths.Project), Assert.Single(finding.Evidence).Path);
    }

    [Fact]
    public void RejectsInheritedApiPackageWhenAppProjectDoesNotDeclareItDirectly()
    {
        var description = Describe(
            "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>",
            buildProps: """<Project><ItemGroup><PackageReference Include="Altinn.App.Api" Version="8.11.3" /></ItemGroup></Project>"""
        );

        var finding = new V8ToV9Upgrade().Unsupported(description);

        Assert.NotNull(finding);
        Assert.Equal((FindingKind.Failed, "project.unsupportedSource"), (finding.Kind, finding.Code));
    }

    [Theory]
    [InlineData(
        "<ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"9.0.0-preview.8\" Condition=\"'$(Configuration)' == 'Debug'\" /><PackageReference Include=\"Altinn.App.Api\" Version=\"9.0.0-preview.9\" Condition=\"'$(Configuration)' == 'Release'\" /></ItemGroup>"
    )]
    [InlineData(
        "<ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.3\" Condition=\"'$(Configuration)' == 'Debug'\" /></ItemGroup>"
    )]
    [InlineData(
        "<ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.3\" /><PackageReference Include=\"Altinn.App.Core\" Version=\"8.11.3\" Condition=\"'$(Configuration)' == 'Debug'\" /></ItemGroup>"
    )]
    [InlineData("<ItemGroup><PackageReference Include=\"Altinn.App.Api\" /></ItemGroup>")]
    [InlineData("<ItemGroup><PackageReference Remove=\"Altinn.App.Api\" /></ItemGroup>")]
    public void RejectsConditionalRemovedOrUnresolvedApiReferences(string itemGroup)
    {
        var project = $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              {itemGroup}
            </Project>
            """;

        var finding = new V8ToV9Upgrade().Unsupported(Describe(project));

        Assert.NotNull(finding);
        Assert.Equal((FindingKind.Failed, "project.unsupportedSource"), (finding.Kind, finding.Code));
        Assert.Equal(AppPath.Parse(AppPaths.Project), Assert.Single(finding.Evidence).Path);
    }

    [Fact]
    public void ReportsUneditableVersionForExactV8FromPropertyCentralManagementChildElementOrVersionOverride()
    {
        var fromProperty = Describe(
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
                <AppVersion>8.11.3</AppVersion>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="$(AppVersion)" />
              </ItemGroup>
            </Project>
            """
        );
        var fromCentral = Describe(
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="Altinn.App.Api" /></ItemGroup>
            </Project>
            """,
            packagesProps: """
            <Project>
              <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
              <ItemGroup><PackageVersion Include="Altinn.App.Api" Version="8.11.3" /></ItemGroup>
            </Project>
            """
        );
        var fromChildElement = Describe(
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api">
                  <Version>8.11.3</Version>
                </PackageReference>
              </ItemGroup>
            </Project>
            """
        );
        var fromVersionOverride = Describe(
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.11.3" VersionOverride="8.11.3" />
              </ItemGroup>
            </Project>
            """
        );

        var upgrade = new V8ToV9Upgrade();
        foreach (var description in new[] { fromProperty, fromCentral, fromChildElement, fromVersionOverride })
        {
            var finding = upgrade.Unsupported(description);
            Assert.NotNull(finding);
            Assert.Equal((FindingKind.Manual, "project.uneditableVersion"), (finding.Kind, finding.Code));
            Assert.Equal(AppPath.Parse(AppPaths.Project), Assert.Single(finding.Evidence).Path);
        }
    }

    [Theory]
    [InlineData("8.11.3", true)]
    [InlineData("8.*", false)]
    [InlineData("7.0.0", false)]
    [InlineData("$(Unknown)", false)]
    public void CentralPackageManagementRequiresExactV8PinToReportUneditable(string version, bool exactV8)
    {
        var description = Describe(
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="Altinn.App.Api" /></ItemGroup>
            </Project>
            """,
            packagesProps: $"""
            <Project>
              <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
              <ItemGroup><PackageVersion Include="Altinn.App.Api" Version="{version}" /></ItemGroup>
            </Project>
            """
        );

        var finding = new V8ToV9Upgrade().Unsupported(description);

        Assert.NotNull(finding);
        Assert.Equal(
            exactV8
                ? (FindingKind.Manual, "project.uneditableVersion")
                : (FindingKind.Failed, "project.unsupportedSource"),
            (finding.Kind, finding.Code)
        );
        Assert.Equal(AppPath.Parse(AppPaths.Project), Assert.Single(finding.Evidence).Path);
    }

    [Fact]
    public void PropertyResolvedV8WithIncompatibleCoreIsUnsupportedSource()
    {
        var description = Describe(
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
                <AppVersion>8.11.3</AppVersion>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="$(AppVersion)" />
                <PackageReference Include="Altinn.App.Core" Version="7.5.0" />
              </ItemGroup>
            </Project>
            """
        );

        var finding = new V8ToV9Upgrade().Unsupported(description);

        Assert.NotNull(finding);
        Assert.Equal((FindingKind.Failed, "project.unsupportedSource"), (finding.Kind, finding.Code));
    }

    [Fact]
    public void AcceptsAppsUsingProjectReferencesDirectlyOrFromDirectoryBuildProps()
    {
        var direct = Describe(
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <ProjectReference Include="../../../src/Altinn.App.Api/Altinn.App.Api.csproj" />
                <ProjectReference Include="../../../src/Altinn.App.Core/Altinn.App.Core.csproj" />
              </ItemGroup>
            </Project>
            """
        );
        var fromBuildProps = Describe(
            """<Project Sdk="Microsoft.NET.Sdk.Web" />""",
            buildProps: """
            <Project>
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)../src/Altinn.App.Api/Altinn.App.Api.csproj" />
              </ItemGroup>
            </Project>
            """
        );

        var upgrade = new V8ToV9Upgrade();

        Assert.Null(upgrade.Unsupported(direct));
        Assert.Null(upgrade.Unsupported(fromBuildProps));
    }

    [Fact]
    public async Task HonorsParentDirectoryBuildPropsWithinStudioOrGitBoundaryOnly()
    {
        var root = Directory.CreateTempSubdirectory("studioctl-unsupported-parent-props-");
        try
        {
            var studio = root.FullName;
            var appsDir = Path.Join(studio, "src", "test", "apps");
            var appRoot = Path.Join(appsDir, "sample-app");
            Directory.CreateDirectory(Path.Join(appRoot, "App"));
            await File.WriteAllTextAsync(
                Path.Join(appsDir, "Directory.Build.props"),
                """
                <Project>
                  <ItemGroup>
                    <ProjectReference Include="../../App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj" />
                    <ProjectReference Include="../../App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj" />
                  </ItemGroup>
                </Project>
                """,
                TestContext.Current.CancellationToken
            );
            await File.WriteAllTextAsync(
                Path.Join(appRoot, "App", "App.csproj"),
                """<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""",
                TestContext.Current.CancellationToken
            );
            var description = new Checkout(appRoot).Read(TestContext.Current.CancellationToken).Description;

            // Without a .git or Studio boundary, does not walk above the app folder.
            var withoutBoundary = UpgradeWithoutSdkCheck();
            Assert.Null(await withoutBoundary.Preflight(appRoot, TestContext.Current.CancellationToken));
            Assert.Equal("project.unsupportedSource", withoutBoundary.Unsupported(description)?.Code);

            // With Studio root boundary, inherits the shared parent Directory.Build.props.
            var viaStudio = UpgradeWithoutSdkCheck(new V9ProjectMode.UseStudioProjects(studio));
            Assert.Null(await viaStudio.Preflight(appRoot, TestContext.Current.CancellationToken));
            Assert.Null(viaStudio.Unsupported(description));

            // With a .git boundary at the enclosing repo root, discovers it without an explicit studioRoot too.
            Directory.CreateDirectory(Path.Join(studio, ".git"));
            var viaGit = UpgradeWithoutSdkCheck();
            Assert.Null(await viaGit.Preflight(appRoot, TestContext.Current.CancellationToken));
            Assert.Null(viaGit.Unsupported(description));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void ReturnsNullWhenAppProjectIsMissingMalformedOrAtAnotherPath()
    {
        var missing = Describe(TestApp.Empty());
        var malformed = Describe("<Project>");
        var renamedInApp = Describe(
            TestApp
                .Empty()
                .WithFile(
                    "App/Custom.csproj",
                    """<Project Sdk="Microsoft.NET.Sdk.Web"><ItemGroup><PackageReference Include="Altinn.App.Api" Version="7.5.0" /></ItemGroup></Project>"""
                )
        );
        var onlyOtherProject = Describe(
            TestApp
                .Empty()
                .WithFile(
                    "Tests/Tests.csproj",
                    """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>"""
                )
        );

        var upgrade = new V8ToV9Upgrade();

        Assert.Null(upgrade.Unsupported(missing));
        Assert.Null(upgrade.Unsupported(malformed));
        Assert.Null(upgrade.Unsupported(renamedInApp));
        Assert.Null(upgrade.Unsupported(onlyOtherProject));
    }

    [Theory]
    [InlineData("<PackageReference Include=\"Altinn.App.Api\" Version=\"7.5.0\" />")]
    [InlineData("<PackageReference Include=\"Altinn.App.Api.Experimental\" Version=\"8.11.3-pr.1\" />")]
    [InlineData("<PackageReference Include=\"Custom.Wrapper.AltinnApps\" Version=\"1.0.0\" />")]
    [InlineData("")]
    public async Task EnginePlanReturnsUnsupportedWithNoStepsForUnsupportedSourceApps(string packageItems)
    {
        var files = TestApp
            .Empty()
            .WithFile(
                AppPaths.Project,
                $"""
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>net8.0</TargetFramework>
                    <AssemblyName>Altinn.App</AssemblyName>
                  </PropertyGroup>
                  <ItemGroup>
                    {packageItems}
                    <PackageReference Include="Swashbuckle.AspNetCore" Version="6.5.0" />
                  </ItemGroup>
                </Project>
                """
            )
            .WithFile(
                AppPaths.Dockerfile,
                "FROM mcr.microsoft.com/dotnet/sdk:8.0-alpine AS build\nENTRYPOINT [\"dotnet\", \"Altinn.App.dll\"]\n"
            )
            .WithFile(AppPaths.Metadata, """{"id":"ttd/app","dataTypes":[{"id":"model","taskId":"Task_1"}]}""");
        using var app = new AppFolder(files);
        var progress = new List<UpgradeProgress>();

        var plan = await new UpgradeEngine().Plan(
            new UpgradeRequest(app.Root, UpgradeWithoutSdkCheck()),
            progress.Add,
            TestContext.Current.CancellationToken
        );

        Assert.Equal(UpgradeOutcome.Unsupported, plan.Outcome);
        Assert.False(plan.CanApply);
        Assert.Empty(plan.Steps);
        Assert.Empty(plan.Changes);
        Assert.Empty(progress);
        var problem = Assert.IsType<Finding>(plan.Problem);
        Assert.Equal((FindingKind.Failed, "project.unsupportedSource"), (problem.Kind, problem.Code));
        Assert.Equal(AppPath.Parse(AppPaths.Project), Assert.Single(problem.Evidence).Path);
        foreach (var path in files.Paths)
            Assert.Equal(files.ReadText(path), app.Text(path));
    }

    [Theory]
    [InlineData("8.11.3", true)]
    [InlineData("8.*", false)]
    [InlineData("7.0.0", false)]
    [InlineData("$(Unknown)", false)]
    public async Task EnginePlanReturnsUnsupportedWithNoStepsForCentralPackageManagement(string version, bool exactV8)
    {
        var files = TestApp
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
            .WithFile(
                AppPaths.Project,
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>net8.0</TargetFramework>
                    <AssemblyName>Altinn.App</AssemblyName>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Altinn.App.Api" />
                  </ItemGroup>
                </Project>
                """
            )
            .WithFile(
                AppPaths.Dockerfile,
                "FROM mcr.microsoft.com/dotnet/sdk:8.0-alpine AS build\nENTRYPOINT [\"dotnet\", \"Altinn.App.dll\"]\n"
            )
            .WithFile(
                AppPaths.Metadata,
                """{"id":"ttd/app","dataTypes":[{"id":"model","taskId":"Task_1"},{"id":123}]}"""
            );
        using var app = new AppFolder(files);
        var progress = new List<UpgradeProgress>();

        var plan = await new UpgradeEngine().Plan(
            new UpgradeRequest(app.Root, UpgradeWithoutSdkCheck()),
            progress.Add,
            TestContext.Current.CancellationToken
        );

        Assert.Equal(UpgradeOutcome.Unsupported, plan.Outcome);
        Assert.False(plan.CanApply);
        Assert.Empty(plan.Steps);
        Assert.Empty(plan.Changes);
        Assert.Empty(progress);
        var problem = Assert.IsType<Finding>(plan.Problem);
        Assert.Equal(
            exactV8
                ? (FindingKind.Manual, "project.uneditableVersion")
                : (FindingKind.Failed, "project.unsupportedSource"),
            (problem.Kind, problem.Code)
        );
        Assert.Equal(AppPath.Parse(AppPaths.Project), Assert.Single(problem.Evidence).Path);
        foreach (var path in files.Paths)
            Assert.Equal(files.ReadText(path), app.Text(path));
    }
}
