using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class RemovedPackageTests
{
    private const string Id = "project.test";

    private static Task<UpgradeRun> Run(string project, string packageId = "Swashbuckle.AspNetCore") =>
        UpgradeRun.Of(
            TestApp.Empty().WithFile(AppPaths.Project, project),
            new RemovedPackage(Id, "Test", packageId, "It is not needed.")
        );

    [Fact]
    public async Task TheReferenceIsRemovedAndTheRestOfTheProjectStaysAsWritten()
    {
        var run = await Run(
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.0.0" />
                <!-- API documentation -->
                <PackageReference Include="Swashbuckle.AspNetCore" Version="6.5.0" />
              </ItemGroup>
            </Project>
            """
        );

        Assert.Equal(
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.0.0" />
                <!-- API documentation -->
              </ItemGroup>
            </Project>
            """,
            run.Text(AppPaths.Project)
        );
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal([AppPath.Parse(AppPaths.Project)], step.ChangedFiles);
        var finding = Assert.Single(step.Findings);
        Assert.Equal((FindingKind.Changed, "project.packageRemoved"), (finding.Kind, finding.Code));
        Assert.Equal(
            "Removed the Swashbuckle.AspNetCore package reference from App/App.csproj. It is not needed.",
            finding.Message
        );
    }

    [Theory]
    [InlineData("swashbuckle.aspnetcore", "Swashbuckle.AspNetCore")]
    [InlineData("microsoft.extensions.logging.debug", "Microsoft.Extensions.Logging.Debug")]
    public async Task APackageIsFoundByItsIdInAnyCaseAndAGroupItLeavesEmptyGoesWithIt(string written, string packageId)
    {
        var run = await Run(
            $"""
            <Project>
              <ItemGroup>
                <PackageReference Include="{written}" Version="1.0.0" />
              </ItemGroup>
              <ItemGroup Condition="'$(Configuration)' == 'Debug'">
                <PackageReference Include="{packageId}">
                  <Version>1.0.0</Version>
                </PackageReference>
              </ItemGroup>
            </Project>
            """,
            packageId
        );

        Assert.Equal("<Project>\n</Project>", run.Text(AppPaths.Project));
        Assert.Single(run.Step(Id).Findings);
    }

    [Fact]
    public async Task AProjectWithoutTheReferenceIsLeftAlone()
    {
        const string project = """
            <Project>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.0.0" />
                <PackageReference Update="Swashbuckle.AspNetCore" Version="6.5.0" />
              </ItemGroup>
            </Project>
            """;

        var run = await Run(project);

        Assert.Equal(project, run.Text(AppPaths.Project));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Empty(step.ChangedFiles);
        Assert.Empty(step.Findings);
    }

    [Fact]
    public async Task AnAppWithoutAProjectFileIsLeftAlone()
    {
        var run = await UpgradeRun.Of(TestApp.Empty(), new RemovedPackage(Id, "Test", "Swashbuckle.AspNetCore", ""));

        Assert.Empty(run.Step(Id).Findings);
    }
}
