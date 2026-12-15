using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class CodelistsPackageMigrationTests : IDisposable
{
    private static readonly string[] _published = ["8.0.3", "9.0.0-preview.1", "9.0.0-preview.2"];

    private readonly TempAppFolder _app = new();
    private readonly List<string> _searched = [];

    public void Dispose() => _app.Dispose();

    private Task<(IReadOnlyList<string> Versions, PackageTarget.SearchFailed? Error)> Published(string packageId)
    {
        _searched.Add(packageId);
        return Task.FromResult<(IReadOnlyList<string>, PackageTarget.SearchFailed?)>((_published, null));
    }

    private string Project(string codelistsReference) =>
        _app.Write(
            "App.csproj",
            $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="9.0.0-preview.17" />
                {codelistsReference}
              </ItemGroup>
            </Project>
            """
        );

    private static string? CodelistsVersion(string projectFile) =>
        XDocument
            .Load(projectFile)
            .Descendants("PackageReference")
            .Single(e => e.Attribute("Include")?.Value == "Altinn.Codelists")
            .Attribute("Version")
            ?.Value;

    private static Task<MigrationResult> Migrate(
        string project,
        int targetMajorVersion,
        Func<string, Task<(IReadOnlyList<string> Versions, PackageTarget.SearchFailed? Error)>> publishedVersions
    ) =>
        TempAppFolder.ApplyAsync(
            CodelistsPackageMigration.Migrate(
                project,
                targetMajorVersion,
                publishedVersions,
                TestContext.Current.CancellationToken
            )
        );

    [Theory]
    [InlineData("0.8.0")]
    [InlineData("[0.8.0]")]
    [InlineData("8.0.3")]
    [InlineData("8.*")]
    public async Task Migrate_MovesAnOlderVersionToTheNewestOfTheTargetMajor(string version)
    {
        var project = Project($"""<PackageReference Include="Altinn.Codelists" Version="{version}" />""");

        var result = await Migrate(project, 9, Published);

        Assert.Equal("9.0.0-preview.2", CodelistsVersion(project));
        Assert.False(result.RequiresManualFollowUp);
        Assert.Single(result.Findings, finding => finding.Message.Contains("to 9.0.0-preview.2"));
    }

    [Fact]
    public async Task Migrate_LeavesAVersionOfTheTargetMajor()
    {
        var project = Project("""<PackageReference Include="Altinn.Codelists" Version="9.0.0-preview.1" />""");

        var result = await Migrate(project, 9, Published);

        Assert.Equal("9.0.0-preview.1", CodelistsVersion(project));
        Assert.Empty(result.Findings);
        Assert.Empty(_searched);
    }

    [Fact]
    public async Task Migrate_DoesNothingForAnAppWithoutCodelists()
    {
        var project = Project("");

        var result = await Migrate(project, 9, Published);

        Assert.Empty(result.Findings);
        Assert.Empty(_searched);
    }

    [Fact]
    public async Task Migrate_AsksForManualWork_WhenNoVersionOfTheTargetMajorIsPublished()
    {
        var project = Project("""<PackageReference Include="Altinn.Codelists" Version="8.0.3" />""");

        var result = await Migrate(
            project,
            9,
            _ => Task.FromResult<(IReadOnlyList<string>, PackageTarget.SearchFailed?)>((["8.0.2", "8.0.3"], null))
        );

        Assert.Equal("8.0.3", CodelistsVersion(project));
        Assert.True(result.RequiresManualFollowUp);
    }

    [Fact]
    public async Task Migrate_AsksForManualWork_WhenTheVersionComesFromAProperty()
    {
        var project = Project("""<PackageReference Include="Altinn.Codelists" Version="$(CodelistsVersion)" />""");

        var result = await Migrate(project, 9, Published);

        Assert.Equal("$(CodelistsVersion)", CodelistsVersion(project));
        Assert.True(result.RequiresManualFollowUp);
    }

    [Fact]
    public async Task Migrate_ReturnsUnavailable_WhenPackageSearchFails()
    {
        var project = Project("""<PackageReference Include="Altinn.Codelists" Version="8.0.3" />""");

        var result = await Migrate(
            project,
            9,
            id =>
                Task.FromResult<(IReadOnlyList<string>, PackageTarget.SearchFailed?)>(
                    ([], new PackageTarget.SearchFailed(id, 1, "feed unreachable"))
                )
        );

        Assert.Equal(MigrationStatus.Unavailable, result.Status);
        var finding = Assert.Single(result.Findings);
        Assert.Equal("project.codelistsSearchFailed", finding.Code);
        Assert.Equal("8.0.3", CodelistsVersion(project));
    }
}
