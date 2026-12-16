using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V7ToV8;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class V8PackageFloorsTests
{
    private static Task<UpgradeRun> Run(string project) =>
        UpgradeRun.Of(TestApp.Empty().WithFile(AppPaths.Project, project), new V8PackageFloors());

    [Fact]
    public async Task RaisesEachLowerReferenceOnce()
    {
        const string project = """
            <Project>
              <ItemGroup>
                <PackageReference Include="Swashbuckle.AspNetCore" Version="6.5.0" />
                <PackageReference Include="azure.identity" Version="[1.12.0]" />
                <PackageReference Include="Azure.Extensions.AspNetCore.Configuration.Secrets" Version="1.3.0" />
                <PackageReference Include="Azure.Monitor.OpenTelemetry.Exporter" Version="1.3.0" />
              </ItemGroup>
            </Project>
            """;
        var run = await Run(project);

        Assert.Equal(
            project
                .Replace("6.5.0", "9.0.3", StringComparison.Ordinal)
                .Replace("[1.12.0]", "[1.14.2]", StringComparison.Ordinal)
                .Replace("1.3.0", "1.4.0", StringComparison.Ordinal),
            run.Text(AppPaths.Project)
        );
        Assert.Equal(4, run.Findings.Count());
        Assert.All(
            run.Findings,
            finding => Assert.Equal((FindingKind.Changed, "project.packageRaised"), (finding.Kind, finding.Code))
        );
        Assert.Empty((await Run(run.Text(AppPaths.Project))).Findings);
    }

    [Theory]
    [InlineData("1.14.2")]
    [InlineData("1.15.0")]
    public async Task KeepsSufficientVersionsAndAddsNoMissingPackages(string version)
    {
        var project =
            $"""<Project><ItemGroup><PackageReference Include="Azure.Identity" Version="{version}" /></ItemGroup></Project>""";
        var run = await Run(project);

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Empty(run.Findings);
    }

    [Theory]
    [InlineData("$(AzureVersion)")]
    [InlineData("[1.15.0, 2.0.0)")]
    public async Task LeavesInexactVersionsForManualReview(string version)
    {
        var project =
            $"""<Project><ItemGroup><PackageReference Include="Azure.Identity" Version="{version}" /></ItemGroup></Project>""";
        var run = await Run(project);

        Assert.Equal(project, run.Text(AppPaths.Project));
        var finding = Assert.Single(run.Findings);
        Assert.Equal((FindingKind.Manual, "project.checkPackage"), (finding.Kind, finding.Code));
    }
}
