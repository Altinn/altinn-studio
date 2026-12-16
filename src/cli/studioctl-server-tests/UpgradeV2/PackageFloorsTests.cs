using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Studioctl.Tests.UpgradeV2;

public sealed class PackageFloorsTests
{
    private const string Id = "project.packageFloors";
    private const string Target = "9.0.0-preview.12";

    private static PackageNeeds Group(string framework, params (string Id, string Range)[] deps) =>
        new(framework, [.. deps.Select(dep => new NeededPackage(dep.Id, VersionRange.Parse(dep.Range)))]);

    private static PublishedPackages DefaultPackages =>
        new([
            new PublishedPackage(
                "Altinn.App.Api",
                [
                    new PublishedVersion(
                        NuGetVersion.Parse(Target),
                        [
                            Group(
                                "net11.0",
                                ("Altinn.App.Core", $"[{Target}, )"),
                                ("Azure.Identity", "[1.21.0, )"),
                                ("Altinn.Common.PEP", "[5.0.0, )"),
                                ("Altinn.Platform.Storage.Interface", "[5.0.0-rc.4, )")
                            ),
                        ]
                    ),
                ]
            ),
            new PublishedPackage(
                "Altinn.App.Core",
                [
                    new PublishedVersion(
                        NuGetVersion.Parse(Target),
                        [Group("net11.0", ("Altinn.Common.PEP", "[5.1.0, )"), ("Altinn.Platform.Models", "[1.6.1, )"))]
                    ),
                ]
            ),
            new PublishedPackage(
                "Azure.Identity",
                [new PublishedVersion(NuGetVersion.Parse("1.21.0"), [Group("net11.0", ("Azure.Core", "[1.45.0, )"))])]
            ),
        ]);

    private static Task<UpgradeRun> Run(string project, PublishedPackages? packages = null, bool useDefault = true) =>
        UpgradeRun.Of(
            UpgradeRun
                .Snapshot(TestApp.Empty().WithFile(AppPaths.Project, project))
                .Given(V9Packages.Value, useDefault ? packages ?? DefaultPackages : packages),
            new PackageFloors()
        );

    [Fact]
    public async Task UsesTheManifestOfTheNewerPrereleaseTheProjectKeeps()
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
        var run = await Run(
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

        Assert.Contains("1.21.0", run.Text(AppPaths.Project));
        Assert.Equal("project.packageRaised", Assert.Single(run.Findings).Code);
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
        // Does not walk transitive dependencies of direct dependencies (Azure.Core via Azure.Identity).
        Assert.Contains("Include=\"Azure.Core\" Version=\"1.0.0\"", text);

        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.All(
            step.Findings,
            finding => Assert.Equal((FindingKind.Changed, "project.packageRaised"), (finding.Kind, finding.Code))
        );
        Assert.Equal(
            ["azure.identity", "Altinn.Common.PEP", "Altinn.Platform.Storage.Interface"],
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
    public async Task UsesTheDependencyGroupForTheTargetFramework()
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

        var run = await Run(
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Azure.Identity" Version="1.15.0" />
              </ItemGroup>
            </Project>
            """,
            packages
        );

        Assert.Contains("Include=\"Azure.Identity\" Version=\"1.21.0\"", run.Text(AppPaths.Project));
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

        var run = await Run(project, packages: null, useDefault: false);

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Empty(run.Step(Id).Findings);
    }
}
