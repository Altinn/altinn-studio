using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class ImplicitUsingsTests
{
    private const string Id = "project.implicitUsings";

    private static Task<UpgradeRun> Run(string project) =>
        UpgradeRun.Of(TestApp.Empty().WithFile(AppPaths.Project, project), new ImplicitUsings());

    private static IEnumerable<string> Codes(UpgradeRun run) => run.Step(Id).Findings.Select(finding => finding.Code);

    [Fact]
    public async Task TheTemplateProjectGetsThePropertyAndTheGlobalUsingAfterIt()
    {
        var run = await Run(
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.0.0" />
              </ItemGroup>
              <PropertyGroup>
                <GenerateDocumentationFile>true</GenerateDocumentationFile>
              </PropertyGroup>
            </Project>
            """
        );

        Assert.Equal(
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
              <ItemGroup>
                <Using Include="Altinn.App.Core.Features" />
              </ItemGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.0.0" />
              </ItemGroup>
              <PropertyGroup>
                <GenerateDocumentationFile>true</GenerateDocumentationFile>
              </PropertyGroup>
            </Project>
            """,
            run.Text(AppPaths.Project)
        );
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.All(step.Findings, finding => Assert.Equal(FindingKind.Changed, finding.Kind));
        Assert.Equal(["project.implicitUsingsEnabled", "project.globalUsingAdded"], Codes(run));
    }

    [Theory]
    [InlineData("enable", "<Using Include=\"Altinn.App.Core.Features\" />")]
    [InlineData("True", "<Using Include=\"System.Text.Json; Altinn.App.Core.Features\" />")]
    [InlineData("Enable", "<Using Include=\"Altinn.App.Core.Features\" Alias=\"\" />")]
    public async Task AProjectThatHasBothIsLeftAlone(string value, string item)
    {
        var project = $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <ImplicitUsings>{value}</ImplicitUsings>
              </PropertyGroup>
              <ItemGroup>
                {item}
              </ItemGroup>
            </Project>
            """;

        var run = await Run(project);

        Assert.Equal(project, run.Text(AppPaths.Project));
        Assert.Empty(run.Step(Id).ChangedFiles);
        Assert.Empty(run.Step(Id).Findings);
    }

    [Theory]
    [InlineData("disable")]
    [InlineData("false")]
    public async Task APropertyThatTurnsThemOffIsTurnedOn(string value)
    {
        var run = await Run(
            $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <ImplicitUsings>{value}</ImplicitUsings>
              </PropertyGroup>
              <ItemGroup>
                <Using Include="Altinn.App.Core.Features" />
              </ItemGroup>
            </Project>
            """
        );

        Assert.Contains(
            "<ImplicitUsings>enable</ImplicitUsings>",
            run.Text(AppPaths.Project),
            StringComparison.Ordinal
        );
        Assert.Equal(["project.implicitUsingsEnabled"], Codes(run));
    }

    [Fact]
    public async Task TheGlobalUsingJoinsTheOthers()
    {
        var run = await Run(
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.0.0" />
              </ItemGroup>
              <ItemGroup>
                <Using Include="System.Text.Json" />
              </ItemGroup>
            </Project>
            """
        );

        Assert.Equal(
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.0.0" />
              </ItemGroup>
              <ItemGroup>
                <Using Include="System.Text.Json" />
                <Using Include="Altinn.App.Core.Features" />
              </ItemGroup>
            </Project>
            """,
            run.Text(AppPaths.Project)
        );
        Assert.Equal(["project.globalUsingAdded"], Codes(run));
    }

    [Theory]
    [InlineData("<Using Include=\"Altinn.App.Core.Features\" Alias=\"Features\" />")]
    [InlineData("<Using Include=\"Altinn.App.Core.Features\" Static=\"true\" />")]
    [InlineData("<Using Include=\"Altinn.App.Core.Features\" />\n    <Using Remove=\"Altinn.App.Core.Features\" />")]
    public async Task AUsingThatDoesNotBringTheNamespaceIntoScopeDoesNotCount(string items)
    {
        var run = await Run(
            $"""
            <Project>
              <PropertyGroup>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
              <ItemGroup>
                {items}
              </ItemGroup>
            </Project>
            """
        );

        Assert.EndsWith(
            "    <Using Include=\"Altinn.App.Core.Features\" />\n  </ItemGroup>\n</Project>",
            run.Text(AppPaths.Project),
            StringComparison.Ordinal
        );
        Assert.Equal(["project.globalUsingAdded"], Codes(run));
    }

    [Fact]
    public async Task AProjectWithoutAPropertyGroupGetsOne()
    {
        var run = await Run("<Project Sdk=\"Microsoft.NET.Sdk.Web\"></Project>");

        Assert.Equal(
            "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><ImplicitUsings>enable</ImplicitUsings></PropertyGroup><ItemGroup><Using Include=\"Altinn.App.Core.Features\" /></ItemGroup></Project>",
            run.Text(AppPaths.Project)
        );
    }

    [Fact]
    public async Task RedundantUsingsRemovesDirectivesMadeRedundantByImplicitUsings()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Project,
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>net8.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """
            )
            .WithFile(
                "App/Program.cs",
                """
                using System;
                using System.Threading.Tasks;
                using Altinn.App.Api.Extensions;
                using Altinn.App.Core.Features;
                using Microsoft.Extensions.DependencyInjection;

                var builder = WebApplication.CreateBuilder(args);

                """
            );

        var run = await UpgradeRun.Of(app, new ImplicitUsings(), new RedundantUsings());

        Assert.Equal(
            """
            using Altinn.App.Api.Extensions;

            var builder = WebApplication.CreateBuilder(args);

            """,
            run.Text("App/Program.cs")
        );
    }
}
