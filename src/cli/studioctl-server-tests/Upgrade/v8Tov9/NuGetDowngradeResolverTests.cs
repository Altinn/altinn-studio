using System.Text.Json;
using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.ProjectFile;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.Domain;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class NuGetDowngradeResolverTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task FailedRestoreWithoutDowngrades_RequiresManualFollowUp()
    {
        _app.Write("../NuGet.Config", "<configuration><packageSources><clear /></packageSources></configuration>");
        var projectFile = _app.Write("App.csproj", "<Project Sdk=\"Missing.Sdk\" />");

        var (result, api) = await new NuGetDowngradeResolver(
            new PackageTarget.Available(SemanticVersion.Parse("9.0.0-preview.10"))
        ).ResolveAsync(_app.Root, projectFile, TempAppFolder.DirectEdits, TestContext.Current.CancellationToken);

        Assert.Null(api);
        Assert.True(result.RequiresManualFollowUp);
        var finding = Assert.Single(result.Findings);
        Assert.Equal("project.restoreFailed", finding.Code);
        Assert.Equal("App/App.csproj", Assert.Single(finding.Evidence).Path);
        var failure = Assert.IsType<RestoreFailure>(finding.Detail);
        Assert.NotEqual(0, failure.ExitCode);
        Assert.Contains("Missing.Sdk", failure.Diagnostic);
        Assert.DoesNotContain("Missing.Sdk", JsonSerializer.Serialize(finding), StringComparison.Ordinal);
        Assert.DoesNotContain(_app.Root, JsonSerializer.Serialize(finding), StringComparison.Ordinal);

        var todo = Assert.Single(result.Todos);
        Assert.Contains("dotnet restore", todo);
        Assert.Contains("Missing.Sdk", todo);
    }

    [Theory]
    [InlineData("Version")]
    [InlineData("version")]
    public void SetPackageReferenceVersions_RaisesExistingReferenceOnly(string metadataName)
    {
        var csproj = _app.Write(
            "App.csproj",
            $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Azure.Identity" {metadataName}="1.17.1" />
              </ItemGroup>
            </Project>
            """
        );

        var rewriter = new ProjectFileRewriter(csproj);
        var updated = rewriter.SetPackageReferenceVersions(
            new Dictionary<string, string> { ["Azure.Identity"] = "1.21.0", ["Not.Referenced"] = "9.9.9" }
        );

        FileInstallation.ApplyAll(rewriter.PlanEdits(TestContext.Current.CancellationToken));
        Assert.Contains("Azure.Identity", updated);
        Assert.DoesNotContain("Not.Referenced", updated);

        var doc = XDocument.Load(csproj);
        var reference = Assert.Single(doc.Descendants("PackageReference"));
        Assert.Equal("Azure.Identity", reference.Attribute("Include")?.Value);
        Assert.Equal("1.21.0", reference.Attribute(metadataName)?.Value);
        Assert.Equal(2, reference.Attributes().Count());
    }
}
