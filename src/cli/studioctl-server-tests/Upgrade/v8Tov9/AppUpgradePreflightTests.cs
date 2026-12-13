using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.StudioctlServer.Studioctl;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class AppUpgradePreflightTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task RunAsync_GlobalJsonPinsAMissingSdk_RefusesBeforeChangingTheApp()
    {
        WriteApp();
        var globalJson = _app.Write(
            "../global.json",
            """{ "sdk": { "version": "999.0.100", "rollForward": "disable" } }"""
        );
        var before = Snapshot();

        var result = await RunUpgrade();

        AssertRefusedWithoutWrites(result, before);
        Assert.Contains(Path.GetFullPath(globalJson), result.Message);
        Assert.Contains("999.0.100", result.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_SdkRequirementFails_RefusesBeforeChangingTheApp(bool appSdkFails)
    {
        WriteApp();
        var appProjectFolder = Path.Combine(_app.Root, "App");
        var calls = new List<(string Directory, string MinimumVersion, CancellationToken CancellationToken)>();
        var sdkProblem = UpgradeFinding.Failed(
            "sdk.start",
            new SdkSelection(_app.Root, V9SdkRequirement.MinimumVersion, StartError: "SDK requirement failed.")
        );
        var before = Snapshot();

        var result = await RunUpgrade(
            (directory, minimumVersion, cancellationToken) =>
            {
                calls.Add((directory, minimumVersion, cancellationToken));
                return Task.FromResult<UpgradeFinding?>(appSdkFails && directory == _app.Root ? null : sdkProblem);
            }
        );

        AssertRefusedWithoutWrites(result, before);
        Assert.Equal(sdkProblem, result.Summary?.Problem);
        Assert.Contains("SDK requirement failed.", result.Message, StringComparison.Ordinal);
        var expectedDirectories = appSdkFails ? new[] { _app.Root, appProjectFolder } : new[] { _app.Root };
        Assert.Equal(expectedDirectories, calls.Select(call => call.Directory));
        Assert.All(
            calls,
            call =>
            {
                Assert.Equal(V9SdkRequirement.MinimumVersion, call.MinimumVersion);
                Assert.Equal(TestContext.Current.CancellationToken, call.CancellationToken);
            }
        );
    }

    [Fact]
    public async Task RunAsync_MissingAppProject_ReportsTheProjectBeforeCheckingTheSdk()
    {
        var sdkChecked = false;

        var result = await RunUpgrade(
            (_, _, _) =>
            {
                sdkChecked = true;
                return Task.FromResult<UpgradeFinding?>(UpgradeFinding.Failed("sdk.start"));
            }
        );

        Assert.False(sdkChecked);
        Assert.True(result.IsValid);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Project file does not exist", result.Error);
        Assert.Contains(Path.Combine(_app.Root, "App/App.csproj"), result.Error);
    }

    private void WriteApp()
    {
        _app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="Altinn.App.Api" Version="8.7.0" /></ItemGroup>
            </Project>
            """
        );
        _app.Write("Program.cs", "public static class Program { public static void Main() { } }");
        _app.Write("../Dockerfile", "FROM mcr.microsoft.com/dotnet/sdk:8.0-alpine AS build\n");
    }

    private Dictionary<string, byte[]> Snapshot() =>
        Directory
            .EnumerateFiles(_app.Root, "*", SearchOption.AllDirectories)
            .ToDictionary(file => file, File.ReadAllBytes);

    private void AssertRefusedWithoutWrites(AppUpgradeResult result, Dictionary<string, byte[]> before)
    {
        Assert.False(result.IsValid);
        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Output);
        Assert.Empty(result.Error);
        Assert.Empty(UpgradePresentation.Steps(result));
        var after = Snapshot();
        Assert.Equal(before.Keys.Order(), after.Keys.Order());
        Assert.All(before, file => Assert.Equal(file.Value, after[file.Key]));
    }

    private async Task<AppUpgradeResult> RunUpgrade(
        Func<string, string, CancellationToken, Task<UpgradeFinding?>>? findSdkProblem = null
    )
    {
        using var service = findSdkProblem is null ? new AppUpgradeService() : new AppUpgradeService(findSdkProblem);
        return await service.RunAsync(
            new AppUpgradeRequest(
                UpgradeKinds.V9,
                _app.Root,
                StudioRoot: null,
                ConvertPackageReferences: false,
                AllowDirty: true
            ),
            TestContext.Current.CancellationToken
        );
    }
}
