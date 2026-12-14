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

        var (result, api, restored) = await new NuGetDowngradeResolver(
            new PackageTarget.Available(SemanticVersion.Parse("9.0.0-preview.10"))
        ).Resolve(
            _app.Root,
            projectFile,
            TempAppFolder.DirectEdits,
            (_, _, _) => { },
            TestContext.Current.CancellationToken
        );

        Assert.Null(api);
        Assert.False(restored);
        Assert.True(result.RequiresManualFollowUp);
        var finding = Assert.Single(result.Findings);
        Assert.Equal("project.restoreFailed", finding.Code);
        Assert.Equal("App/App.csproj", Assert.Single(finding.Evidence).Path);

        var todo = Assert.Single(result.Todos);
        Assert.Contains("dotnet restore", todo);
        Assert.Contains("Missing.Sdk", todo);
    }

    [Fact]
    public void RepairUsesTheHighestReportedVersionRegardlessOfOrder()
    {
        PackageDowngrade[] diagnostics =
        [
            new("Example", "1.9.0", "1.0.0"),
            new("EXAMPLE", "1.10.0-preview.10", "1.0.0"),
            new("Example", "1.10.0-preview.2", "1.0.0"),
        ];

        var expected = new PackageDowngrade("Example", "1.10.0-preview.10", "1.0.0");
        Assert.Equal(expected, Assert.Single(NuGetDowngradeResolver.RequiredFloors(diagnostics)));
        Assert.Equal(expected, Assert.Single(NuGetDowngradeResolver.RequiredFloors(diagnostics.Reverse())));
    }

    [Theory]
    [InlineData("3.0.0", true)]
    [InlineData("$(PackageVersion)", false)]
    [InlineData("[2,4)", false)]
    public void RepairKeepsNewerPinsAndLeavesIndirectReferencesForReview(string version, bool canRaise)
    {
        var project = _app.Write(
            "App.csproj",
            $"""
            <Project><ItemGroup>
              <PackageReference Include="Example" Version="1.0.0" Condition="'$(Configuration)' == 'Debug'" />
              <PackageReference Include="Example" Version="{version}" Condition="'$(Configuration)' == 'Release'" />
            </ItemGroup></Project>
            """
        );
        var rewriter = new ProjectFileRewriter(project);

        var status = rewriter.RaisePackageVersion("Example", "2.0.0");

        Assert.Equal(
            canRaise ? ProjectFileRewriter.PackageRepair.Raised : ProjectFileRewriter.PackageRepair.NeedsReview,
            status
        );
        var edits = rewriter.PlanEdits(TestContext.Current.CancellationToken);
        Assert.Equal(canRaise, edits.Count > 0);
        UpgradeWorkspace.ApplyDirect(edits);
        Assert.Equal(
            [canRaise ? "2.0.0" : "1.0.0", version],
            XDocument
                .Load(project)
                .Descendants("PackageReference")
                .Select(reference => reference.Attribute("Version")?.Value)
        );
    }

    [Theory]
    [InlineData("Version")]
    [InlineData("version")]
    public void RaisePackageVersion_UpdatesExistingAttributeOnly(string metadataName)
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
        Assert.Equal(
            ProjectFileRewriter.PackageRepair.Raised,
            rewriter.RaisePackageVersion("Azure.Identity", "1.21.0")
        );
        Assert.Equal(
            ProjectFileRewriter.PackageRepair.MissingReference,
            rewriter.RaisePackageVersion("Not.Referenced", "9.9.9")
        );

        UpgradeWorkspace.ApplyDirect(rewriter.PlanEdits(TestContext.Current.CancellationToken));

        var doc = XDocument.Load(csproj);
        var reference = Assert.Single(doc.Descendants("PackageReference"));
        Assert.Equal("Azure.Identity", reference.Attribute("Include")?.Value);
        Assert.Equal("1.21.0", reference.Attribute(metadataName)?.Value);
        Assert.Equal(2, reference.Attributes().Count());
    }

    [Fact]
    public void RaisePackageVersion_RaisesBracketedExactPinAndPreservesBrackets()
    {
        var csproj = _app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Azure.Identity" Version="[1.17.1]" />
                <PackageReference Include="Already.High" Version="[2.0.0]" />
              </ItemGroup>
            </Project>
            """
        );

        var rewriter = new ProjectFileRewriter(csproj);
        Assert.Equal(
            ProjectFileRewriter.PackageRepair.Raised,
            rewriter.RaisePackageVersion("Azure.Identity", "1.21.0")
        );
        Assert.Equal(
            ProjectFileRewriter.PackageRepair.NeedsReview,
            rewriter.RaisePackageVersion("Already.High", "1.21.0")
        );

        UpgradeWorkspace.ApplyDirect(rewriter.PlanEdits(TestContext.Current.CancellationToken));
        Assert.Contains("Include=\"Azure.Identity\" Version=\"[1.21.0]\"", _app.Read("App.csproj"));
        Assert.Contains("Include=\"Already.High\" Version=\"[2.0.0]\"", _app.Read("App.csproj"));
    }
}
