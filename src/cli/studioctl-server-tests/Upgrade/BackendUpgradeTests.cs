using Altinn.Studio.Cli.Upgrade.Legacy.Backend.v7Tov8.BackendUpgrade;
using Studioctl.Tests.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade;

public sealed class BackendUpgradeTests
{
    [Theory]
    [InlineData("Altinn.App.Api", "9.0.0", "Altinn.App.Core", null, 2)]
    [InlineData("Altinn.App.Api", "8.8.0", "Altinn.App.Core", null, 2)]
    [InlineData("Altinn.App.Api", "6.0.0", "Altinn.App.Core", null, 2)]
    [InlineData("Altinn.App.Api", "7.2.0", "altinn.app.core", "9.0.0", 2)]
    [InlineData("Altinn.App.Api", null, "Altinn.App.Core", "7.2.0", 2)]
    [InlineData("Altinn.App.Api", "$(AppVersion)", "Altinn.App.Core", null, 2)]
    [InlineData("altinn.app.api", "7.2.0", "altinn.app.core", "7.2.0", 1)]
    [InlineData("Altinn.App.Api", "[8.7.0]", "Altinn.App.Core", "8.7.0", 1)]
    public async Task UnsupportedVersionsAndMissingDockerfileStopBeforeAnyRewrite(
        string apiId,
        string? api,
        string coreId,
        string? core,
        int expectedExitCode
    )
    {
        using var app = new TempAppFolder();
        var project = $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                {Reference(apiId, api)}
                {Reference(coreId, core)}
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
