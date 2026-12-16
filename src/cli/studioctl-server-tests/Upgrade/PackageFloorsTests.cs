using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Studioctl.Tests.Upgrade;

public sealed class PackageFloorsTests
{
    private const string Id = "project.packageFloors";
    private const string Target = "9.0.0-preview.18";

    private static PackageNeeds Group(string framework, params (string Id, string Range)[] deps) =>
        new(framework, [.. deps.Select(dep => new NeededPackage(dep.Id, VersionRange.Parse(dep.Range)))]);

    private static Task<UpgradeRun> Run(string project)
    {
        var result = RestoreResult.Read(
            """
            {
              "targets": {
                "net11.0": {
                  "Altinn.App.Api/9.0.0": {"type":"package","dependencies":{
                    "Azure.Identity":"1.21.0","Altinn.Common.PEP":"5.0.0","Altinn.Platform.Storage.Interface":"5.0.0-rc.4"
                  }},
                  "Altinn.App.Core/9.0.0": {"type":"package","dependencies":{
                    "altinn.common.pep":"[5.1.0, 6.0.0)","Altinn.Platform.Models":"1.6.1"
                  }},
                  "Azure.Identity/1.21.0": {"type":"package","dependencies":{"Azure.Core":"1.45.0"}},
                  "Azure.Core/1.0.0": {"type":"package"}
                }
              },
              "logs":[{"level":"Error","code":"NU1605","libraryId":"Azure.Core","message":"Downgrade"}]
            }
            """u8.ToArray()
        );

        return Run(project, new V9Packages(V8App.V9Published, result.Minimums));
    }

    private static Task<UpgradeRun> Run(string project, V9Packages? packages) =>
        UpgradeRun.Of(
            UpgradeRun.Snapshot(TestApp.Empty().WithFile(AppPaths.Project, project)).Given(V9Packages.Value, packages),
            new PackageFloors()
        );

    private static string ForRestore(string project, PublishedPackages packages)
    {
        Assert.True(ProjectFileDocument.TryParse(System.Text.Encoding.UTF8.GetBytes(project), out var document, out _));
        var target = V9Packages.Target(packages);
        Assert.NotNull(target);
        return V9Packages.ForRestore(document, packages, target).Value;
    }

    [Fact]
    public void ThePrivateProjectUsesTheVersionsThatTheMigrationsWillWrite()
    {
        var target = NuGetVersion.Parse(Target);
        var packages = new PublishedPackages([
            new PublishedPackage(
                "Altinn.App.Api",
                [new PublishedVersion(target, [Group("net11.0", ("Example", "2.0.0"))])]
            ),
            new PublishedPackage("Altinn.App.Core", [new PublishedVersion(target, [])]),
            new PublishedPackage(
                "Extension",
                [
                    new PublishedVersion(NuGetVersion.Parse("1.0.0"), [Group("net8.0", ("Altinn.App.Core", "8.0.0"))]),
                    new PublishedVersion(NuGetVersion.Parse("3.0.0"), [Group("net11.0", ("Altinn.App.Core", Target))]),
                ]
            ),
        ]);

        var text = ForRestore(
            """
            <Project>
              <PropertyGroup><TargetFramework>net8.0-windows</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.0.0" />
                <PackageReference Include="Extension" Version="1.0.0" />
                <PackageReference Include="Example" Version="[1.0.0]" />
                <PackageReference Include="Swashbuckle.AspNetCore" Version="6.5.0" />
              </ItemGroup>
            </Project>
            """,
            packages
        );

        Assert.Contains("net11.0-windows", text);
        Assert.Contains($"Include=\"Altinn.App.Api\" Version=\"{Target}\"", text);
        Assert.Contains("""Include="Extension" Version="3.0.0" """.Trim(), text);
        Assert.Contains("""Include="Example" Version="[2.0.0]" """.Trim(), text);
        Assert.DoesNotContain("Swashbuckle", text);
    }

    [Fact]
    public void UsesTheManifestOfTheNewerPrereleaseTheProjectKeeps()
    {
        var release = NuGetVersion.Parse("9.0.0");
        var preview = NuGetVersion.Parse("9.1.0-preview.1");
        var packages = new PublishedPackages([
            new PublishedPackage(
                "Altinn.App.Api",
                [
                    new PublishedVersion(release, [Group("net11.0", ("Azure.Identity", "1.20.0"))]),
                    new PublishedVersion(preview, [Group("net11.0", ("Azure.Identity", "1.21.0"))]),
                ]
            ),
            new PublishedPackage(
                "Altinn.App.Core",
                [new PublishedVersion(release, []), new PublishedVersion(preview, [])]
            ),
        ]);
        var text = ForRestore(
            """
            <Project>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="[9.1.0-preview.1]" />
                <PackageReference Include="Azure.Identity" Version="1.17.1" />
              </ItemGroup>
            </Project>
            """,
            packages
        );

        Assert.Contains("1.21.0", text);
    }

    [Fact]
    public async Task RaisesDirectReferencesBelowTheV9FloorsAndKeepsHigherOnes()
    {
        var run = await Run(
            $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.11.3" />
                <PackageReference Include="azure.identity" version="1.17.1" />
                <PackageReference Include="Altinn.Common.PEP" Version="4.0.0" />
                <PackageReference Include="Altinn.Platform.Storage.Interface" Version="5.0.0-rc.1" />
                <PackageReference Include="Altinn.Platform.Models" Version="2.0.0" />
                <PackageReference Include="Azure.Core" Version="1.0.0" />
              </ItemGroup>
            </Project>
            """
        );

        var text = run.Text(AppPaths.Project);
        // App library itself is not touched by PackageFloors.
        Assert.Contains("Include=\"Altinn.App.Api\" Version=\"8.11.3\"", text);
        // Preserves attribute casing and raises to floor.
        Assert.Contains("Include=\"azure.identity\" version=\"1.21.0\"", text);
        // Takes the higher floor across Api (5.0.0) and Core (5.1.0).
        Assert.Contains("Include=\"Altinn.Common.PEP\" Version=\"5.1.0\"", text);
        // Handles prerelease floors.
        Assert.Contains("Include=\"Altinn.Platform.Storage.Interface\" Version=\"5.0.0-rc.4\"", text);
        // Leaves already-higher pin alone.
        Assert.Contains("Include=\"Altinn.Platform.Models\" Version=\"2.0.0\"", text);
        Assert.Contains("Include=\"Azure.Core\" Version=\"1.45.0\"", text);

        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.All(
            step.Findings,
            finding => Assert.Equal((FindingKind.Changed, "project.packageRaised"), (finding.Kind, finding.Code))
        );
        Assert.Equal(
            ["azure.identity", "Altinn.Common.PEP", "Altinn.Platform.Storage.Interface", "Azure.Core"],
            step.Findings.Select(finding => Assert.Single(finding.Evidence).Symbol)
        );
    }

    [Fact]
    public async Task PreservesBracketedExactPinWhenRaising()
    {
        var run = await Run(
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Azure.Identity" Version="[1.17.1]" />
                <PackageReference Include="Altinn.Platform.Models" Version="[2.0.0]" />
              </ItemGroup>
            </Project>
            """
        );

        Assert.Contains("Include=\"Azure.Identity\" Version=\"[1.21.0]\"", run.Text(AppPaths.Project));
        Assert.Contains("Include=\"Altinn.Platform.Models\" Version=\"[2.0.0]\"", run.Text(AppPaths.Project));
        Assert.Single(run.Step(Id).Findings);
    }

    [Theory]
    [InlineData("<PackageReference Include=\"Azure.Identity\" Version=\"$(AzureVersion)\" />")]
    [InlineData("<PackageReference Include=\"Azure.Identity\" Version=\"1.*\" />")]
    [InlineData("<PackageReference Include=\"Azure.Identity\" Version=\"[1.0.0, 2.0.0)\" />")]
    [InlineData("<PackageReference Include=\"Azure.Identity\" />")]
    [InlineData("<PackageReference Include=\"Azure.Identity\" Version=\"1.17.1\" Condition=\"true\" />")]
    [InlineData("<PackageReference Include=\"Azure.Identity\" Version=\"1.17.1\" VersionOverride=\"1.17.1\" />")]
    public async Task ReportsManualWhenADirectDependencyBelowOrUncheckableCannotBeRaised(string reference)
    {
        var project = $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                {reference}
              </ItemGroup>
            </Project>
            """;

        var run = await Run(project);

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Manual, run.Step(Id).Status);
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((FindingKind.Manual, "project.checkPackage"), (finding.Kind, finding.Code));
    }

    [Theory]
    [InlineData("<PackageReference Include=\"Azure.Identity\" Version=\"[2.0.0, 3.0.0)\" />")]
    [InlineData("<PackageReference Include=\"Azure.Identity\" Version=\"2.*\" />")]
    [InlineData(
        "<PackageReference Include=\"Azure.Identity\" Version=\"1.21.0\" Condition=\"'$(Configuration)' == 'Debug'\" /><PackageReference Include=\"Azure.Identity\" Version=\"2.0.0\" Condition=\"'$(Configuration)' == 'Release'\" />"
    )]
    public async Task LeavesNonEditableReferenceAloneWhenItsLowerBoundAlreadyMeetsTheFloor(string reference)
    {
        var project = $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                {reference}
              </ItemGroup>
            </Project>
            """;

        var run = await Run(project);

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public void UsesTheDependencyGroupForTheTargetFramework()
    {
        var packages = new PublishedPackages([
            new PublishedPackage(
                "Altinn.App.Api",
                [
                    new PublishedVersion(
                        NuGetVersion.Parse(Target),
                        [
                            Group("net8.0", ("Azure.Identity", "[1.10.0, )")),
                            Group("net11.0", ("Azure.Identity", "[1.21.0, )")),
                            Group("net12.0", ("Azure.Identity", "[2.0.0, )")),
                        ]
                    ),
                ]
            ),
            new PublishedPackage("Altinn.App.Core", [new PublishedVersion(NuGetVersion.Parse(Target), [])]),
        ]);

        var text = ForRestore(
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Azure.Identity" Version="1.15.0" />
              </ItemGroup>
            </Project>
            """,
            packages
        );

        Assert.Contains("1.21.0", text);
    }

    [Fact]
    public async Task DoesNothingWhenThereIsNoTargetVersion()
    {
        const string project = """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Azure.Identity" Version="1.15.0" />
              </ItemGroup>
            </Project>
            """;

        var run = await Run(project, packages: null);

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Empty(run.Step(Id).Findings);
    }
}
