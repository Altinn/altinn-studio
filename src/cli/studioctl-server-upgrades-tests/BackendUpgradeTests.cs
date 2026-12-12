using Altinn.Studio.StudioctlServer.Upgrades.Migrations.Backend.v7Tov8.BackendUpgrade;
using Altinn.Studio.StudioctlServer.Upgrades.Tests.v8Tov9;

namespace Altinn.Studio.StudioctlServer.Upgrades.Tests;

public sealed class BackendUpgradeTests
{
    [Theory]
    [InlineData("9.0.0", null, 2)]
    [InlineData("8.8.0", null, 2)]
    [InlineData("6.0.0", null, 2)]
    [InlineData("7.2.0", "9.0.0", 2)]
    [InlineData(null, "7.2.0", 2)]
    [InlineData("$(AppVersion)", null, 2)]
    [InlineData("7.2.0", null, 1)]
    [InlineData("[8.7.0]", "8.7.0", 1)]
    public async Task UnsupportedVersionsAndMissingDockerfileStopBeforeAnyRewrite(
        string? api,
        string? core,
        int expectedExitCode
    )
    {
        using var app = new TempAppFolder();
        var project = $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                {Reference("Altinn.App.Api", api)}
                {Reference("Altinn.App.Core", core)}
              </ItemGroup>
            </Project>
            """;
        var path = app.Write("App.csproj", project);
        using var error = new StringWriter();
        var result = await BackendUpgrade.RunAsync(
            new BackendUpgradeOptions(
                ProjectFolder: Path.GetDirectoryName(path) ?? throw new InvalidOperationException(),
                ProjectFile: "App.csproj",
                ProcessFile: "process.bpmn",
                AppSettingsFolder: ".",
                TargetVersion: "8.7.0",
                TargetFramework: "net8.0",
                SkipCodeUpgrade: true,
                SkipProcessUpgrade: false,
                SkipCsprojUpgrade: false,
                SkipDockerfileUpgrade: false,
                SkipAppSettingsUpgrade: false,
                Output: TextWriter.Null,
                Error: error,
                CancellationToken: TestContext.Current.CancellationToken
            )
        );

        Assert.Equal(expectedExitCode, result);
        Assert.Contains(expectedExitCode == 2 ? "Altinn.App.Api" : "Dockerfile", error.ToString());
        Assert.Equal(project, app.Read("App.csproj"));

        static string Reference(string package, string? version) =>
            version is null ? "" : $"""<PackageReference Include="{package}" Version="{version}" />""";
    }
}
