using System.ComponentModel;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.StudioctlServer.Studioctl;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class V9SdkRequirementTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    [Theory]
    [InlineData("11.0.100")]
    [InlineData("11.0.200")]
    [InlineData("12.0.100-preview.1")]
    public async Task FindProblem_CompatibleSelectedSdk_PassesWithoutListingInstalledSdks(string sdk)
    {
        var problem = await FindProblem(new(0, sdk + "\n", ""));

        Assert.Null(problem);
    }

    [Theory]
    [InlineData("11.0.100-rc.3.26522.148")]
    [InlineData("10.0.401")]
    public async Task FindProblem_OldSelectedSdk_RequiresTheMinimumSdk(string sdk)
    {
        var problem = await FindProblem(new(0, sdk, ""), new(0, $"{sdk} [/dotnet/sdk]\n", ""));

        Assert.NotNull(problem);
        Assert.Contains(sdk, problem);
        Assert.Contains(UpgradeEngine.MinimumV9SdkVersion, problem);
        Assert.Contains("https://dotnet.microsoft.com/download/dotnet/11.0", problem);
    }

    [Theory]
    [InlineData("11.0.100", false)]
    [InlineData("12.0.100-preview.1", true)]
    public async Task FindProblem_NewerSdkInstalledButNotSelected_RequiresChangingGlobalJson(
        string newerSdk,
        bool needsAllowPrerelease
    )
    {
        var globalJson = _app.Write("../global.json", """{ "sdk": { "version": "10.0.401" } }""");

        var problem = await FindProblem(
            new(0, "10.0.401", ""),
            new(0, $"10.0.401 [/dotnet/sdk]\n{newerSdk} [/dotnet/sdk]\n", "")
        );

        Assert.NotNull(problem);
        Assert.Contains("10.0.401", problem);
        Assert.Contains(Path.GetFullPath(globalJson), problem);
        Assert.Contains("sdk.version", problem);
        Assert.Contains(newerSdk, problem);
        Assert.Equal(needsAllowPrerelease, problem.Contains("allowPrerelease", StringComparison.Ordinal));
        Assert.DoesNotContain("https://", problem);
    }

    [Fact]
    public async Task FindProblem_VersionProbeFails_LabelsBothDiagnosticStreamsWithoutListingSdks()
    {
        _app.Write("../global.json", """{ "sdk": { "version": "11.0.100" } }""");
        const string stdout = "8.0.414 [/dotnet/sdk]\n11.0.100-rc.2.26504.105 [/dotnet/sdk]";
        const string stderr =
            "A compatible .NET SDK was not found.\nInstalled SDKs:\nhttps://aka.ms/dotnet/sdk-not-found";

        var problem = await FindProblem(new(155, stdout, stderr));

        Assert.NotNull(problem);
        Assert.Contains("155", problem);
        Assert.EndsWith(
            $"dotnet stderr:{Environment.NewLine}{stderr}{Environment.NewLine}{Environment.NewLine}dotnet stdout:{Environment.NewLine}{stdout}",
            problem
        );
        Assert.Contains(UpgradeEngine.MinimumV9SdkVersion, problem);
        Assert.DoesNotContain("not installed", problem);
        Assert.DoesNotContain("Set sdk.version", problem);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a version")]
    public async Task FindProblem_VersionProbeSucceedsWithoutAVersion_Refuses(string stdout)
    {
        var problem = await FindProblem(new(0, stdout, ""));

        Assert.NotNull(problem);
        Assert.Contains(_app.Root, problem);
        Assert.Contains(UpgradeEngine.MinimumV9SdkVersion, problem);
        if (stdout.Length > 0)
            Assert.Contains(stdout, problem);
    }

    [Fact]
    public async Task FindProblem_InstalledSdkProbeFails_DoesNotTreatPartialOutputAsAnInventory()
    {
        const string stderr = "Failed to enumerate installed SDK directories.";
        var problem = await FindProblem(new(0, "10.0.401", ""), new(42, "11.0.100 [/dotnet/sdk]", stderr));

        Assert.NotNull(problem);
        Assert.Contains("42", problem);
        Assert.Contains(stderr, problem);
        Assert.Contains("11.0.100 [/dotnet/sdk]", problem);
        Assert.DoesNotContain("Set sdk.version", problem);
        Assert.DoesNotContain("https://dotnet.microsoft.com/download", problem);
    }

    [Fact]
    public async Task FindProblem_InstalledSdkProbeSucceedsWithEmptyInventory_LinksTheDownload()
    {
        var problem = await FindProblem(new(0, "10.0.401", ""), new(0, "", ""));

        Assert.NotNull(problem);
        Assert.Contains("https://dotnet.microsoft.com/download/dotnet/11.0", problem);
    }

    [Fact]
    public async Task FindProblem_DotnetCannotStart_LinksTheRequiredSdk()
    {
        var failure = await V9SdkRequirement.FindProblem(
            _app.Root,
            UpgradeEngine.MinimumV9SdkVersion,
            (_, _, _) => throw new Win32Exception(2),
            TestContext.Current.CancellationToken
        );

        Assert.NotNull(failure);
        Assert.Equal("sdk.start", failure.Code);
        var problem = UpgradePresentation.Problem(failure);
        Assert.Contains(UpgradeEngine.MinimumV9SdkVersion, problem);
        Assert.Contains("https://dotnet.microsoft.com/download/dotnet/11.0", problem);
    }

    [Fact]
    public async Task FindProblem_NestedGlobalJson_ReportsTheConfigurationUsedFromApp()
    {
        var rootGlobalJson = _app.Write("../global.json", """{ "sdk": { "version": "11.0.100" } }""");
        var appGlobalJson = _app.Write("global.json", """{ "sdk": { "version": "10.0.401" } }""");

        var problem = await FindProblem(
            new(0, "10.0.401", ""),
            new(0, "10.0.401 [/dotnet/sdk]\n11.0.100 [/dotnet/sdk]\n", ""),
            Path.Combine(_app.Root, "App")
        );

        Assert.NotNull(problem);
        Assert.Contains(appGlobalJson, problem);
        Assert.DoesNotContain(Path.GetFullPath(rootGlobalJson), problem);
    }

    private async Task<string?> FindProblem(
        V9SdkRequirement.DotnetResult version,
        V9SdkRequirement.DotnetResult? installed = null,
        string? directory = null
    )
    {
        var problem = await V9SdkRequirement.FindProblem(
            directory ?? _app.Root,
            UpgradeEngine.MinimumV9SdkVersion,
            (workingDirectory, argument, cancellationToken) =>
            {
                Assert.Equal(directory ?? _app.Root, workingDirectory);
                Assert.Equal(TestContext.Current.CancellationToken, cancellationToken);
                return Task.FromResult(
                    argument switch
                    {
                        "--version" => version,
                        "--list-sdks" when installed is { } inventory => inventory,
                        _ => throw new InvalidOperationException($"Unexpected dotnet probe: {argument}"),
                    }
                );
            },
            TestContext.Current.CancellationToken
        );
        return problem is null ? null : UpgradePresentation.Problem(problem);
    }
}
