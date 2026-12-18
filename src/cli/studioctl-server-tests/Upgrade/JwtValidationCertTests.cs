using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

public sealed class JwtValidationCertTests
{
    private const string Id = "project.jwtValidationCert";
    private const string Certificate = "App/JWTValidationCert.cer";

    // The project of the v8 app template.
    private const string TemplateProject = """
        <Project Sdk="Microsoft.NET.Sdk.Web">
          <PropertyGroup>
            <TargetFramework>net8.0</TargetFramework>
          </PropertyGroup>
          <ItemGroup>
            <PackageReference Include="Altinn.App.Api" Version="8.0.0" />
          </ItemGroup>
          <ItemGroup>
            <None Update="JWTValidationCert.cer">
              <CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>
            </None>
          </ItemGroup>
        </Project>
        """;

    private const string ProjectWithout = """
        <Project Sdk="Microsoft.NET.Sdk.Web">
          <PropertyGroup>
            <TargetFramework>net8.0</TargetFramework>
          </PropertyGroup>
          <ItemGroup>
            <PackageReference Include="Altinn.App.Api" Version="8.0.0" />
          </ItemGroup>
        </Project>
        """;

    private static Task<UpgradeRun> Run(TestApp app) => UpgradeRun.Of(app, new JwtValidationCert());

    [Fact]
    public async Task TheTemplatesItemIsRemovedWithTheGroupItLeavesEmpty()
    {
        var run = await Run(TestApp.Empty().WithFile(AppPaths.Project, TemplateProject));

        Assert.Equal(ProjectWithout, run.Text(AppPaths.Project));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal([AppPath.Parse(AppPaths.Project)], step.ChangedFiles);
        var finding = Assert.Single(step.Findings);
        Assert.Equal((FindingKind.Changed, "project.jwtValidationCertItemRemoved"), (finding.Kind, finding.Code));
        Assert.Equal(
            "Removed the JWTValidationCert.cer item from App/App.csproj. Nothing reads the file.",
            finding.Message
        );
    }

    [Fact]
    public async Task TheItemAndTheFileAreRemovedAndTheRestOfTheProjectStaysAsWritten()
    {
        var run = await Run(
            TestApp
                .Empty()
                .WithFile(
                    AppPaths.Project,
                    """
                    <Project Sdk="Microsoft.NET.Sdk.Web">
                      <ItemGroup>
                        <None Update="config\process\process.bpmn">
                          <CopyToOutputDirectory>Always</CopyToOutputDirectory>
                        </None>
                        <None Update=".\jwtvalidationcert.CER">
                          <CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>
                        </None>
                        <!-- The rules -->
                        <Content Include="./JWTValidationCert.cer" CopyToPublishDirectory="Always" />
                        <None Update="certificates/JWTValidationCert.cer" />
                      </ItemGroup>
                    </Project>
                    """
                )
                .WithFile(Certificate, "-----BEGIN CERTIFICATE-----")
                .WithFile(
                    "App/logic/App.cs",
                    "namespace Altinn.App.Logic; // JWTValidationCert.cer\npublic class A { }"
                )
        );

        Assert.Equal(
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <None Update="config\process\process.bpmn">
                  <CopyToOutputDirectory>Always</CopyToOutputDirectory>
                </None>
                <!-- The rules -->
                <None Update="certificates/JWTValidationCert.cer" />
              </ItemGroup>
            </Project>
            """,
            run.Text(AppPaths.Project)
        );
        Assert.False(run.Has(Certificate));
        var step = run.Step(Id);
        Assert.Equal(
            [AppPaths.Project, Certificate],
            step.ChangedFiles.Select(path => path.Value).Order(StringComparer.Ordinal)
        );
        Assert.Equal(
            [
                (FindingKind.Changed, "project.jwtValidationCertItemRemoved"),
                (FindingKind.Changed, "project.jwtValidationCertDeleted"),
            ],
            step.Findings.Select(finding => (finding.Kind, finding.Code))
        );
        Assert.Equal(
            "Deleted App/JWTValidationCert.cer. The app libraries validate tokens with the keys Altinn Authentication "
                + "publishes and do not read it.",
            step.Findings[1].Message
        );
    }

    [Fact]
    public async Task AFileThatCodeNamesIsKeptWithItsItem()
    {
        var run = await Run(
            TestApp
                .Empty()
                .WithFile(AppPaths.Project, TemplateProject)
                .WithFile(Certificate, "-----BEGIN CERTIFICATE-----")
                .WithFile(
                    "App/logic/Tokens.cs",
                    """
                    namespace Altinn.App.Logic;

                    public class Tokens
                    {
                        private const string Path = "JwtValidationCert.cer";
                    }
                    """
                )
        );

        Assert.Equal(TemplateProject, run.Text(AppPaths.Project));
        Assert.True(run.Has(Certificate));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Empty(step.ChangedFiles);
        var finding = Assert.Single(step.Findings);
        Assert.Equal((FindingKind.Info, "project.jwtValidationCertKept"), (finding.Kind, finding.Code));
        Assert.Equal(
            "Kept App/JWTValidationCert.cer, and any item in App/App.csproj that copies it, because "
                + "App/logic/Tokens.cs names it. The app libraries do not read it.",
            finding.Message
        );
    }

    [Fact]
    public async Task AnAppWithoutThemIsLeftAlone()
    {
        var run = await Run(
            TestApp.Empty().WithFile(AppPaths.Project, ProjectWithout).WithFile("App/other.cer", "certificate")
        );

        Assert.Equal(ProjectWithout, run.Text(AppPaths.Project));
        Assert.True(run.Has("App/other.cer"));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Empty(step.ChangedFiles);
        Assert.Empty(step.Findings);
    }

    [Fact]
    public async Task ASecondRunChangesNothing()
    {
        var first = await Run(
            TestApp
                .Empty()
                .WithFile(AppPaths.Project, TemplateProject)
                .WithFile(Certificate, "-----BEGIN CERTIFICATE-----")
        );

        var second = await UpgradeRun.Of(first.Result, new JwtValidationCert());

        Assert.Equal(ProjectWithout, second.Text(AppPaths.Project));
        Assert.False(second.Has(Certificate));
        var step = second.Step(Id);
        Assert.Empty(step.ChangedFiles);
        Assert.Empty(step.Findings);
    }
}
