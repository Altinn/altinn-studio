using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class CodelistsPackageMigrationTests : IDisposable
{
    private static readonly string[] _published = ["8.0.3", "9.0.0-preview.1", "9.0.0-preview.2"];

    private readonly TempAppFolder _app = new();
    private readonly List<string> _searched = [];

    public void Dispose() => _app.Dispose();

    private Task<IReadOnlyList<string>> Published(string packageId)
    {
        _searched.Add(packageId);
        return Task.FromResult<IReadOnlyList<string>>(_published);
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

    [Theory]
    [InlineData("0.8.0")]
    [InlineData("[0.8.0]")]
    [InlineData("8.0.3")]
    [InlineData("8.*")]
    public async Task Migrate_MovesAnOlderVersionToTheNewestOfTheTargetMajor(string version)
    {
        var project = Project($"""<PackageReference Include="Altinn.Codelists" Version="{version}" />""");

        var result = await CodelistsPackageMigration.Migrate(project, 9, Published);

        Assert.Equal("9.0.0-preview.2", CodelistsVersion(project));
        Assert.False(result.RequiresManualFollowUp);
        Assert.Single(result.Messages, message => message.Text.Contains("to 9.0.0-preview.2"));
    }

    [Fact]
    public async Task Migrate_LeavesAVersionOfTheTargetMajor()
    {
        var project = Project("""<PackageReference Include="Altinn.Codelists" Version="9.0.0-preview.1" />""");

        var result = await CodelistsPackageMigration.Migrate(project, 9, Published);

        Assert.Equal("9.0.0-preview.1", CodelistsVersion(project));
        Assert.Empty(result.Messages);
        Assert.Empty(_searched);
    }

    [Fact]
    public async Task Migrate_DoesNothingForAnAppWithoutCodelists()
    {
        var project = Project("");

        var result = await CodelistsPackageMigration.Migrate(project, 9, Published);

        Assert.Empty(result.Messages);
        Assert.Empty(_searched);
    }

    [Fact]
    public async Task Migrate_AsksForManualWork_WhenNoVersionOfTheTargetMajorIsPublished()
    {
        var project = Project("""<PackageReference Include="Altinn.Codelists" Version="8.0.3" />""");

        var result = await CodelistsPackageMigration.Migrate(
            project,
            9,
            _ => Task.FromResult<IReadOnlyList<string>>(["8.0.2", "8.0.3"])
        );

        Assert.Equal("8.0.3", CodelistsVersion(project));
        Assert.True(result.RequiresManualFollowUp);
    }

    [Fact]
    public async Task Migrate_AsksForManualWork_WhenTheVersionComesFromAProperty()
    {
        var project = Project("""<PackageReference Include="Altinn.Codelists" Version="$(CodelistsVersion)" />""");

        var result = await CodelistsPackageMigration.Migrate(project, 9, Published);

        Assert.Equal("$(CodelistsVersion)", CodelistsVersion(project));
        Assert.True(result.RequiresManualFollowUp);
    }
}
