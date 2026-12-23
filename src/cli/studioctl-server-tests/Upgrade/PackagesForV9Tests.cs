using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Studioctl.Tests.Upgrade;

public sealed class PackagesForV9Tests
{
    private const string Id = "project.packagesForV9";
    private const string Target = "9.0.0-preview.18";

    private static PublishedVersion Version(
        string version,
        string framework = "net11.0",
        params (string Id, string Range)[] deps
    ) =>
        new(
            NuGetVersion.Parse(version),
            deps.Length == 0
                ? []
                :
                [
                    new PackageNeeds(
                        framework,
                        [.. deps.Select(dep => new NeededPackage(dep.Id, VersionRange.Parse(dep.Range)))]
                    ),
                ]
        );

    private static PublishedPackage AppLibraryPackage(string id, params string[] versions) =>
        new(id, [.. versions.Select(v => new PublishedVersion(NuGetVersion.Parse(v), []))]);

    private static PublishedPackages Published(params PublishedPackage[] extra) =>
        new([AppLibraryPackage("Altinn.App.Api", Target), AppLibraryPackage("Altinn.App.Core", Target), .. extra]);

    private static PublishedPackage Codelists =>
        new(
            "Altinn.Codelists",
            [
                Version("0.8.0", "net8.0", ("Altinn.App.Core", "[8.0.0, )")),
                Version("8.0.3", "net8.0", ("Altinn.App.Core", "[8.0.0, )")),
                Version("9.0.0-preview.1", "net10.0", ("Altinn.App.Core", "[9.0.0-preview.5, )")),
                Version("9.0.0-preview.2", "net11.0", ("Altinn.App.Core", "[9.0.0-preview.10, )")),
                Version("9.0.0-preview.3", "net11.0", ("Altinn.App.Core", "[9.0.0-preview.10, )")),
            ]
        );

    private static Task<UpgradeRun> Run(string project, PublishedPackages? packages = null) =>
        UpgradeRun.Of(
            UpgradeRun
                .Snapshot(TestApp.Empty().WithFile(AppPaths.Project, project))
                .WithPackages(packages ?? Published(Codelists)),
            new PackagesForV9()
        );

    [Theory]
    [InlineData("0.8.0")]
    [InlineData("[0.8.0]")]
    [InlineData("8.0.3")]
    [InlineData("9.0.0-preview.1")]
    public async Task MovesCodelistsToLowestVersionBuiltForV9AtOrAboveMinimum(string current)
    {
        var run = await Run(
            $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{Target}" />
                <PackageReference Include="Altinn.Codelists" Version="{current}" />
              </ItemGroup>
            </Project>
            """
        );

        Assert.Contains("Include=\"Altinn.Codelists\" Version=\"9.0.0-preview.2\"", run.Text(AppPaths.Project));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal((FindingKind.Changed, "project.packageForV9"), (finding.Kind, finding.Code));
        Assert.Equal("Altinn.Codelists", Assert.Single(finding.Evidence).Symbol);
    }

    [Theory]
    [InlineData("Altinn.App.Clients.Fiks", "8.12.19", "project.packageForV9")]
    [InlineData("Altinn.App.Clients.Fiks", "9.0.0-preview.10", "project.packageForV9")]
    [InlineData("Altinn.App.Clients.Fiks.Experimental", "8.12.0-pr.5532", "project.pullRequestBuildReplaced")]
    public async Task MovesTheFiksClientToTheVersionOfTheAppLibrary(string package, string version, string code)
    {
        var run = await Run(
            $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{Target}" />
                <PackageReference Include="{package}" Version="{version}" />
              </ItemGroup>
            </Project>
            """,
            Published(AppLibraryPackage("Altinn.App.Clients.Fiks", "8.12.19", "9.0.0-preview.10", Target))
        );

        Assert.Contains($"Include=\"Altinn.App.Clients.Fiks\" Version=\"{Target}\"", run.Text(AppPaths.Project));
        Assert.Equal(code, Assert.Single(run.Step(Id).Findings).Code);
    }

    [Fact]
    public void TheTargetIsAVersionTheReferencedFiksClientHasToo()
    {
        PublishedPackages Sources(params string[] fiks) =>
            new([
                AppLibraryPackage("Altinn.App.Api", Target, "9.0.0-preview.19"),
                AppLibraryPackage("Altinn.App.Core", Target, "9.0.0-preview.19"),
                AppLibraryPackage("Altinn.App.Clients.Fiks", fiks),
            ]);

        Assert.Equal("9.0.0-preview.19", V9Packages.Target(Sources(Target))?.ToString());
        Assert.Equal(Target, V9Packages.Target(Sources(Target), withFiksClient: true)?.ToString());
        Assert.Equal("9.0.0-preview.19", V9Packages.Target(Sources("8.12.19"), withFiksClient: true)?.ToString());
    }

    [Fact]
    public async Task TheFiksClientFollowsANewerAppLibraryThatTheAppHasChosen()
    {
        const string newer = "9.1.0-preview.1";
        var run = await Run(
            $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{newer}" />
                <PackageReference Include="Altinn.App.Clients.Fiks" Version="8.12.19" />
              </ItemGroup>
            </Project>
            """,
            new PublishedPackages([
                AppLibraryPackage("Altinn.App.Api", "9.0.0", newer),
                AppLibraryPackage("Altinn.App.Core", "9.0.0", newer),
                AppLibraryPackage("Altinn.App.Clients.Fiks", "8.12.19", "9.0.0", newer),
            ])
        );

        Assert.Contains($"Include=\"Altinn.App.Clients.Fiks\" Version=\"{newer}\"", run.Text(AppPaths.Project));
    }

    [Theory]
    [InlineData(
        "<PackageReference Include=\"Altinn.App.Clients.Fiks\" Version=\"$(FiksVersion)\" />",
        "project.packageVersionNotEditable"
    )]
    [InlineData(
        "<PackageReference Include=\"Altinn.App.Clients.Fiks\" Version=\"8.12.19\" /><PackageReference Include=\"Altinn.App.Clients.Fiks.Experimental\" Version=\"8.12.0-pr.1\" />",
        "project.packageVersionNotEditable"
    )]
    [InlineData(
        "<PackageReference Include=\"Altinn.App.Clients.Fiks\" Version=\"8.12.19\" />",
        "project.noPackageForV9"
    )]
    public async Task LeavesAFiksClientItCannotMoveToAPerson(string references, string code)
    {
        var project = $"<Project><ItemGroup>{references}</ItemGroup></Project>";

        var run = await Run(project, Published(AppLibraryPackage("Altinn.App.Clients.Fiks", "8.12.19")));

        Assert.Equal(project, run.Text(AppPaths.Project));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((FindingKind.Manual, code), (finding.Kind, finding.Code));
    }

    [Fact]
    public async Task AnEmptyGroupForTheTargetFrameworkHasNoAppLibraryDependency()
    {
        var current = Version("1.0.0", "net8.0", ("Altinn.App.Core", "8.0.0"));
        var package = new PublishedPackage(
            "Example",
            [
                current with
                {
                    Needs = [.. current.Needs, new PackageNeeds("net11.0", [])],
                },
                Version("2.0.0", "net11.0", ("Altinn.App.Core", Target)),
            ]
        );
        const string project =
            """<Project><ItemGroup><PackageReference Include="Example" Version="1.0.0" /></ItemGroup></Project>""";

        var run = await Run(project, Published(package));

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Empty(run.Findings);
    }

    [Fact]
    public async Task AnUnknownLibraryTargetDoesNotHideAnOlderDependency()
    {
        const string project =
            """<Project><ItemGroup><PackageReference Include="Altinn.Codelists" Version="8.0.3" /></ItemGroup></Project>""";

        var run = await Run(project, new PublishedPackages([Codelists]));

        Assert.Equal(project, run.Text(AppPaths.Project));
        var warning = Assert.Single(run.Findings);
        Assert.Equal("project.packageNotChecked", warning.Code);
        Assert.Contains("the target version of Altinn.App is not known", warning.Message);
    }

    [Fact]
    public async Task WithoutPackageDataEachOtherPackageIsReportedOnce()
    {
        const string project = """
            <Project>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.0.0" />
                <PackageReference Include="Extension" Version="1.0.0" />
                <PackageReference Update="extension" Version="1.1.0" />
                <PackageReference Include="Other" Version="$(OtherVersion)" />
              </ItemGroup>
            </Project>
            """;
        var app = UpgradeRun.Snapshot(TestApp.Empty().WithFile(AppPaths.Project, project));

        var run = await UpgradeRun.Of(app.WithPackages(null), new PackagesForV9());

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(["Extension", "Other"], run.Findings.Select(f => Assert.Single(f.Evidence).Symbol));
        Assert.All(run.Findings, f => Assert.Equal("project.packageNotChecked", f.Code));
    }

    [Fact]
    public async Task LeavesPackageAlreadyBuiltForV9()
    {
        const string project = $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{Target}" />
                <PackageReference Include="Altinn.Codelists" Version="9.0.0-preview.2" />
              </ItemGroup>
            </Project>
            """;

        var run = await Run(project);

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task DoesNotPickAVersionWhoseManifestAsksAboveTheTargetVersion()
    {
        var plugin = new PublishedPackage(
            "Altinn.Plugin",
            [
                Version("1.0.0", "net8.0", ("Altinn.App.Api", "[8.0.0, )")),
                Version("2.0.0", "net11.0", ("Altinn.App.Api", "[9.0.0-preview.19, )")),
            ]
        );
        const string project = $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{Target}" />
                <PackageReference Include="Altinn.Plugin" Version="1.0.0" />
              </ItemGroup>
            </Project>
            """;

        var run = await Run(project, Published(plugin));

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Manual, run.Step(Id).Status);
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((FindingKind.Manual, "project.noPackageForV9"), (finding.Kind, finding.Code));
    }

    [Fact]
    public async Task MovesAPackageThatDependsOnAltinnAppApi()
    {
        var plugin = new PublishedPackage(
            "Altinn.Plugin",
            [
                Version("1.0.0", "net8.0", ("Altinn.App.Api", "[8.0.0, )")),
                Version("2.0.0", "net11.0", ("Altinn.App.Api", "[9.0.0-preview.10, )")),
            ]
        );

        var run = await Run(
            $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{Target}" />
                <PackageReference Include="Altinn.Plugin" Version="1.0.0" />
              </ItemGroup>
            </Project>
            """,
            Published(plugin)
        );

        Assert.Contains("Include=\"Altinn.Plugin\" Version=\"2.0.0\"", run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
    }

    [Fact]
    public async Task ReportsManualWhenSourcesHaveNoV9VersionForAnOlderPackage()
    {
        var fileAnalyzers = new PublishedPackage(
            "Altinn.FileAnalyzers",
            [
                Version("8.0.0", "net8.0", ("Altinn.App.Core", "[8.0.0, )")),
                Version("9.0.0-preview.1", "net10.0", ("Altinn.App.Core", "[9.0.0-preview.5, )")),
            ]
        );
        const string project = $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{Target}" />
                <PackageReference Include="Altinn.FileAnalyzers" Version="8.0.0" />
              </ItemGroup>
            </Project>
            """;

        var run = await Run(project, Published(fileAnalyzers));

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Manual, run.Step(Id).Status);
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((FindingKind.Manual, "project.noPackageForV9"), (finding.Kind, finding.Code));
    }

    [Fact]
    public async Task WarnsAndLeavesAnUnknownPackageAlone()
    {
        const string project = $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{Target}" />
                <PackageReference Include="Private.Library" Version="1.0.0" />
              </ItemGroup>
            </Project>
            """;

        var run = await Run(project, Published());

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((FindingKind.Warning, "project.packageNotChecked"), (finding.Kind, finding.Code));
        Assert.Equal("Private.Library", Assert.Single(finding.Evidence).Symbol);
    }

    [Fact]
    public async Task LeavesPackagesThatDoNotDependOnAltinnAppEvenWithPropertyVersions()
    {
        var json = new PublishedPackage("Newtonsoft.Json", [Version("13.0.3", "net8.0")]);
        const string project = $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{Target}" />
                <PackageReference Include="Newtonsoft.Json" Version="$(JsonVersion)" />
              </ItemGroup>
            </Project>
            """;

        var run = await Run(project, Published(json));

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Empty(run.Step(Id).Findings);
    }

    [Theory]
    [InlineData("<PackageReference Include=\"Altinn.Codelists\" Version=\"$(CodelistsVersion)\" />")]
    [InlineData("<PackageReference Include=\"Altinn.Codelists\" Version=\"8.*\" />")]
    [InlineData("<PackageReference Include=\"Altinn.Codelists\" Version=\"[8.0,9.0)\" />")]
    [InlineData("<PackageReference Include=\"Altinn.Codelists\" />")]
    [InlineData("<PackageReference Include=\"Altinn.Codelists\" Version=\"8.0.3\" Condition=\"true\" />")]
    public async Task ReportsManualWhenAnAppDependentPackageVersionCannotBeEdited(string reference)
    {
        var project = $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{Target}" />
                {reference}
              </ItemGroup>
            </Project>
            """;

        var run = await Run(project);

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Manual, run.Step(Id).Status);
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((FindingKind.Manual, "project.packageVersionNotEditable"), (finding.Kind, finding.Code));
    }

    [Fact]
    public async Task LeavesMultiTargetedPackageWhoseNet11GroupIsAlreadyBuiltForV9()
    {
        var multi = new PublishedPackage(
            "Altinn.Multi",
            [
                new PublishedVersion(
                    NuGetVersion.Parse("2.0.0"),
                    [
                        new PackageNeeds(
                            "net8.0",
                            [new NeededPackage("Altinn.App.Core", VersionRange.Parse("[8.0.0, )"))]
                        ),
                        new PackageNeeds(
                            "net11.0",
                            [new NeededPackage("Altinn.App.Core", VersionRange.Parse("[9.0.0-preview.10, )"))]
                        ),
                    ]
                ),
            ]
        );
        const string project = $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{Target}" />
                <PackageReference Include="Altinn.Multi" Version="2.0.0" />
              </ItemGroup>
            </Project>
            """;

        var run = await Run(project, Published(multi));

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task WarnsWhenTheReferencedVersionIsNotPublishedOnTheSources()
    {
        const string project = $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{Target}" />
                <PackageReference Include="Altinn.Codelists" Version="8.0.99" />
              </ItemGroup>
            </Project>
            """;

        var run = await Run(project);

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((FindingKind.Warning, "project.packageNotChecked"), (finding.Kind, finding.Code));
    }
}
