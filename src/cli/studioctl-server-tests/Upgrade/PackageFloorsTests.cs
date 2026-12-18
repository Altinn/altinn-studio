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

        var app = UpgradeRun.Snapshot(TestApp.Empty().WithFile(AppPaths.Project, project));
        var plan = app.PackagePlan(V8App.V9Published) with { Minimums = result.Minimums };
        return UpgradeRun.Of(app.Given(V9Packages.Value, plan), new PackageFloors());
    }

    [Fact]
    public async Task ThePrivateProjectMatchesTheMigrationsBeforeTheRestoreRaisesPins()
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
                    new PublishedVersion(
                        NuGetVersion.Parse("3.0.0"),
                        [
                            Group("net8.0", ("Altinn.App.Core", "8.0.0")),
                            Group("net11.0", ("Altinn.App.Core", Target)),
                            Group("net12.0", ("Altinn.App.Core", "10.0.0")),
                        ]
                    ),
                ]
            ),
        ]);

        const string project = """
            <Project>
              <PropertyGroup><TargetFramework>net8.0-windows</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.0.0" />
                <PackageReference Include="Extension" Version="1.0.0" />
                <PackageReference Include="Example" Version="[1.0.0]" />
                <PackageReference Include="Swashbuckle.AspNetCore" Version="6.5.0" />
                <PackageReference Include="microsoft.extensions.logging.debug" Version="8.0.0" />
              </ItemGroup>
            </Project>
            """;
        var app = UpgradeRun.Snapshot(TestApp.Empty().WithFile(AppPaths.Project, project));
        var plan = app.PackagePlan(packages);
        Assert.True(ProjectFileDocument.TryParse(System.Text.Encoding.UTF8.GetBytes(project), out var document, out _));
        var proposed = plan.ForRestore(document);
        var text = proposed.Value;
        IMigration[] migrations =
        [
            new ProjectFramework(),
            .. V9Packages.Removals.Select(removal => new RemovedPackage(removal)),
            new PackagesForV9(),
            new PackageFloors(),
        ];
        var run = await UpgradeRun.Of(app.Given(V9Packages.Value, plan), migrations);

        Assert.Equal(proposed.Encode(), run.Bytes(AppPaths.Project));
        Assert.Contains("net11.0-windows", text);
        Assert.Contains($"Include=\"Altinn.App.Api\" Version=\"{Target}\"", text);
        Assert.Contains("""Include="Extension" Version="3.0.0" """.Trim(), text);
        Assert.Contains("""Include="Example" Version="[2.0.0]" """.Trim(), text);
        Assert.DoesNotContain("Swashbuckle", text);
        Assert.DoesNotContain("logging.debug", text);
        Assert.Single(run.Findings, finding => finding.Code == "project.packageNotChecked");

        var restored = plan with
        {
            Minimums = RestoreResult
                .Read(
                    """
                {"targets":{"net11.0-windows":{
                    "Altinn.App.Api/9.0.0-preview.18":{"dependencies":{"Example":"2.0.0"}},
                    "Example/2.0.0":{"dependencies":{"Extension":"4.0.0"}}
                }}}
                """u8.ToArray()
                )
                .Minimums,
        };
        var raised = await UpgradeRun.Of(app.Given(V9Packages.Value, restored), migrations);
        Assert.Contains("""Include="Example" Version="[2.0.0]" """.Trim(), raised.Text(AppPaths.Project));
        Assert.Contains("""Include="Extension" Version="4.0.0" """.Trim(), raised.Text(AppPaths.Project));
        Assert.Equal(
            ["Extension", "Example"],
            raised.Step(Id).Findings.Select(finding => Assert.Single(finding.Evidence).Symbol)
        );
    }

    [Fact]
    public async Task TheRestoredPrereleaseSetsTheFloorEvenWhenAReleaseWasChosen()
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
        const string project = """
            <Project>
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="[9.1.0-preview.1]" />
                <PackageReference Include="Azure.Identity" Version="1.17.1" />
              </ItemGroup>
            </Project>
            """;
        var app = UpgradeRun.Snapshot(TestApp.Empty().WithFile(AppPaths.Project, project));
        var plan = app.PackagePlan(packages);
        Assert.Equal(release, plan.LibraryVersion);
        Assert.Empty(plan.LibraryMoves);
        Assert.Equal(NuGetVersion.Parse("1.21.0"), plan.Minimums["Azure.Identity"]);

        var restored = plan with
        {
            Minimums = RestoreResult
                .Read(
                    """
                {"targets":{"net11.0":{"Altinn.App.Api/9.1.0-preview.1":{"dependencies":{"Azure.Identity":"1.21.0"}}}}}
                """u8.ToArray()
                )
                .Minimums,
        };
        var run = await UpgradeRun.Of(
            app.Given(V9Packages.Value, restored),
            new ProjectFramework(),
            new PackageFloors()
        );
        Assert.Contains("[9.1.0-preview.1]", run.Text(AppPaths.Project));
        Assert.Contains("1.21.0", run.Text(AppPaths.Project));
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
    public async Task DoesNothingWhenThereIsNoTargetVersion()
    {
        const string project = """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Azure.Identity" Version="1.15.0" />
              </ItemGroup>
            </Project>
            """;

        var app = UpgradeRun.Snapshot(TestApp.Empty().WithFile(AppPaths.Project, project));
        var run = await UpgradeRun.Of(app.WithPackages(null), new PackageFloors());

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Empty(run.Step(Id).Findings);
    }
}
