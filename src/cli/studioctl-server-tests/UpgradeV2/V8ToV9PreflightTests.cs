using System.ComponentModel;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Studioctl.Tests.UpgradeV2;

public sealed class V8ToV9PreflightTests : IDisposable
{
    private readonly AppFolder _workspace = new(TestApp.Empty());
    private readonly string _appRoot;

    public V8ToV9PreflightTests()
    {
        _appRoot = _workspace.PathOf("repo");
        Directory.CreateDirectory(_appRoot);
    }

    public void Dispose() => _workspace.Dispose();

    [Theory]
    [InlineData("11.0.100")]
    [InlineData("11.0.200")]
    [InlineData("12.0.100-preview.1")]
    public async Task CompatibleSelectedSdkPassesWithoutListingInstalledSdks(string sdk)
    {
        var problem = await FindProblem(new(0, sdk + "\n", ""));

        Assert.Null(problem);
    }

    [Theory]
    [InlineData("11.0.100-rc.3.26522.148")]
    [InlineData("10.0.401")]
    public async Task OldSelectedSdkRequiresTheMinimumSdk(string sdk)
    {
        var problem = await FindProblem(new(0, sdk, ""), new(0, $"{sdk} [/dotnet/sdk]\n", ""));

        Assert.NotNull(problem);
        Assert.Equal((FindingKind.Failed, "sdk.notInstalled"), (problem.Kind, problem.Code));
        Assert.Contains(sdk, problem.Message, StringComparison.Ordinal);
        Assert.Contains(V8ToV9Upgrade.MinimumSdk.ToString(), problem.Message, StringComparison.Ordinal);
        Assert.Contains("https://dotnet.microsoft.com/download/dotnet/11.0", problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("11.0.100", false)]
    [InlineData("12.0.100-preview.1", true)]
    public async Task NewerSdkInstalledButNotSelectedRequiresChangingGlobalJson(
        string newerSdk,
        bool needsAllowPrerelease
    )
    {
        _workspace.Write("global.json", """{ "sdk": { "version": "10.0.401" } }""");
        var globalJson = _workspace.PathOf("global.json");

        var problem = await FindProblem(
            new(0, "10.0.401", ""),
            new(0, $"10.0.401 [/dotnet/sdk]\n{newerSdk} [/dotnet/sdk]\n", "")
        );

        Assert.NotNull(problem);
        Assert.Equal((FindingKind.Failed, "sdk.notSelected"), (problem.Kind, problem.Code));
        Assert.Contains("10.0.401", problem.Message, StringComparison.Ordinal);
        Assert.Contains(Path.GetFullPath(globalJson), problem.Message, StringComparison.Ordinal);
        Assert.Contains("sdk.version", problem.Message, StringComparison.Ordinal);
        Assert.Contains(newerSdk, problem.Message, StringComparison.Ordinal);
        Assert.Equal(needsAllowPrerelease, problem.Message.Contains("allowPrerelease", StringComparison.Ordinal));
        Assert.DoesNotContain("https://", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task VersionProbeFailsLabelsBothDiagnosticStreamsWithoutListingSdks()
    {
        _workspace.Write("global.json", """{ "sdk": { "version": "11.0.100" } }""");
        const string stdout = "8.0.414 [/dotnet/sdk]\n11.0.100-rc.2.26504.105 [/dotnet/sdk]";
        const string stderr =
            "A compatible .NET SDK was not found.\nInstalled SDKs:\nhttps://aka.ms/dotnet/sdk-not-found";

        var problem = await FindProblem(new(155, stdout, stderr));

        Assert.NotNull(problem);
        Assert.Equal((FindingKind.Failed, "sdk.versionFailed"), (problem.Kind, problem.Code));
        Assert.Contains("155", problem.Message, StringComparison.Ordinal);
        Assert.EndsWith(
            $"dotnet stderr:\n{stderr}\n\ndotnet stdout:\n{stdout}",
            problem.Message,
            StringComparison.Ordinal
        );
        Assert.Contains(V8ToV9Upgrade.MinimumSdk.ToString(), problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("not installed", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Set sdk.version", problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a version")]
    public async Task VersionProbeSucceedsWithoutAVersionRefuses(string stdout)
    {
        var problem = await FindProblem(new(0, stdout, ""));

        Assert.NotNull(problem);
        Assert.Equal((FindingKind.Failed, "sdk.invalidVersion"), (problem.Kind, problem.Code));
        Assert.Contains(_appRoot, problem.Message, StringComparison.Ordinal);
        Assert.Contains(V8ToV9Upgrade.MinimumSdk.ToString(), problem.Message, StringComparison.Ordinal);
        if (stdout.Length > 0)
            Assert.Contains(stdout, problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InstalledSdkProbeFailsDoesNotTreatPartialOutputAsAnInventory()
    {
        const string stderr = "Failed to enumerate installed SDK directories.";
        var problem = await FindProblem(new(0, "10.0.401", ""), new(42, "11.0.100 [/dotnet/sdk]", stderr));

        Assert.NotNull(problem);
        Assert.Equal((FindingKind.Failed, "sdk.listFailed"), (problem.Kind, problem.Code));
        Assert.Contains("42", problem.Message, StringComparison.Ordinal);
        Assert.Contains(stderr, problem.Message, StringComparison.Ordinal);
        Assert.Contains("11.0.100 [/dotnet/sdk]", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Set sdk.version", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("https://dotnet.microsoft.com/download", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InstalledSdkProbeSucceedsWithEmptyInventoryLinksTheDownload()
    {
        var problem = await FindProblem(new(0, "10.0.401", ""), new(0, "", ""));

        Assert.NotNull(problem);
        Assert.Equal((FindingKind.Failed, "sdk.notInstalled"), (problem.Kind, problem.Code));
        Assert.Contains("https://dotnet.microsoft.com/download/dotnet/11.0", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DotnetCannotStartLinksTheRequiredSdk()
    {
        var sdk = await Dotnet.ProbeSdk(
            _appRoot,
            V8ToV9Upgrade.MinimumSdk,
            (_, _, _) => throw new Win32Exception(2),
            TestContext.Current.CancellationToken
        );
        var problem = V8ToV9Upgrade.SdkProblem(_appRoot, sdk);

        Assert.NotNull(problem);
        Assert.Equal((FindingKind.Failed, "sdk.start"), (problem.Kind, problem.Code));
        Assert.Contains(V8ToV9Upgrade.MinimumSdk.ToString(), problem.Message, StringComparison.Ordinal);
        Assert.Contains("https://dotnet.microsoft.com/download/dotnet/11.0", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InstalledSdkProbeCannotStartReportsListStart()
    {
        var sdk = await Dotnet.ProbeSdk(
            _appRoot,
            V8ToV9Upgrade.MinimumSdk,
            (_, argument, _) =>
                argument == "--version"
                    ? Task.FromResult(new Dotnet.CommandResult(0, "10.0.401", ""))
                    : throw new Win32Exception(2),
            TestContext.Current.CancellationToken
        );
        var problem = V8ToV9Upgrade.SdkProblem(_appRoot, sdk);

        Assert.NotNull(problem);
        Assert.Equal((FindingKind.Failed, "sdk.listStart"), (problem.Kind, problem.Code));
        Assert.Contains("10.0.401", problem.Message, StringComparison.Ordinal);
        Assert.Contains("--list-sdks", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NestedGlobalJsonReportsTheConfigurationUsedFromApp()
    {
        _workspace.Write("global.json", """{ "sdk": { "version": "11.0.100" } }""");
        _workspace.Write("repo/global.json", """{ "sdk": { "version": "10.0.401" } }""");
        var outerGlobalJson = _workspace.PathOf("global.json");
        var repoGlobalJson = _workspace.PathOf("repo/global.json");
        var projectFolder = Path.Combine(_appRoot, AppPaths.App);
        Directory.CreateDirectory(projectFolder);

        var problem = await FindProblem(
            new(0, "10.0.401", ""),
            new(0, "10.0.401 [/dotnet/sdk]\n11.0.100 [/dotnet/sdk]\n", ""),
            projectFolder
        );

        Assert.NotNull(problem);
        Assert.Equal((FindingKind.Failed, "sdk.notSelected"), (problem.Kind, problem.Code));
        Assert.Contains(repoGlobalJson, problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(outerGlobalJson, problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OlderSdkWithoutGlobalJsonSaysDotnetDoesNotSelectIt()
    {
        var problem = V8ToV9Upgrade.SdkProblem(
            _appRoot,
            new DotnetSdk.Older(
                NuGetVersion.Parse("10.0.401"),
                [NuGetVersion.Parse("10.0.401"), NuGetVersion.Parse("11.0.100")],
                GlobalJson: null
            )
        );

        Assert.NotNull(problem);
        Assert.Equal((FindingKind.Failed, "sdk.notSelected"), (problem.Kind, problem.Code));
        Assert.Contains("11.0.100", problem.Message, StringComparison.Ordinal);
        Assert.Contains("dotnet does not select it.", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OldSelectedSdkWithGlobalJsonMentionsTheConfigurationFile()
    {
        var globalJson = Path.Combine(_appRoot, "global.json");
        var problem = V8ToV9Upgrade.SdkProblem(
            _appRoot,
            new DotnetSdk.Older(NuGetVersion.Parse("10.0.401"), [NuGetVersion.Parse("10.0.401")], globalJson)
        );

        Assert.NotNull(problem);
        Assert.Equal((FindingKind.Failed, "sdk.notInstalled"), (problem.Kind, problem.Code));
        Assert.Contains(globalJson, problem.Message, StringComparison.Ordinal);
        Assert.Contains("https://dotnet.microsoft.com/download/dotnet/11.0", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GlobalJsonPinningMissingSdkRefusesBeforeChangingTheApp()
    {
        WriteApp();
        _workspace.Write("repo/global.json", """{ "sdk": { "version": "999.0.100", "rollForward": "disable" } }""");
        var globalJson = _workspace.PathOf("repo/global.json");
        var before = Snapshot(_appRoot);

        var plan = await new UpgradeEngine().Plan(
            new UpgradeRequest(_appRoot, new V8ToV9Upgrade()),
            token: TestContext.Current.CancellationToken
        );

        AssertRefusedWithoutWrites(plan, _appRoot, before);
        Assert.Equal("sdk.versionFailed", plan.Problem?.Code);
        Assert.Contains(Path.GetFullPath(globalJson), plan.Problem?.Message ?? "", StringComparison.Ordinal);
        Assert.Contains("999.0.100", plan.Problem?.Message ?? "", StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SdkRequirementFailsInRootOrAppFolderRefusesBeforeChangingTheApp(bool appSdkFails)
    {
        WriteApp();
        var appProjectFolder = Path.Combine(_appRoot, AppPaths.App);
        var calls = new List<(string Directory, NuGetVersion MinimumVersion, CancellationToken Token)>();
        var before = Snapshot(_appRoot);

        var upgrade = new V8ToV9Upgrade(
            (directory, minimum, token) =>
            {
                calls.Add((directory, minimum, token));
                return Task.FromResult<DotnetSdk>(
                    appSdkFails && directory == _appRoot
                        ? new DotnetSdk.Compatible(minimum)
                        : new DotnetSdk.StartFailed("SDK requirement failed.")
                );
            }
        );

        var plan = await new UpgradeEngine().Plan(
            new UpgradeRequest(_appRoot, upgrade),
            token: TestContext.Current.CancellationToken
        );

        AssertRefusedWithoutWrites(plan, _appRoot, before);
        Assert.Equal((FindingKind.Failed, "sdk.start"), (plan.Problem?.Kind, plan.Problem?.Code));
        Assert.Contains("SDK requirement failed.", plan.Problem?.Message ?? "", StringComparison.Ordinal);
        var expectedDirectories = appSdkFails ? new[] { _appRoot, appProjectFolder } : new[] { _appRoot };
        Assert.Equal(expectedDirectories, calls.Select(call => call.Directory));
        Assert.All(
            calls,
            call =>
            {
                Assert.Equal(V8ToV9Upgrade.MinimumSdk, call.MinimumVersion);
                Assert.Equal(TestContext.Current.CancellationToken, call.Token);
            }
        );
    }

    [Fact]
    public async Task PreflightChecksOnlyRootWhenAppFolderDoesNotExist()
    {
        var calls = new List<string>();
        var upgrade = new V8ToV9Upgrade(
            (directory, minimum, _) =>
            {
                calls.Add(directory);
                return Task.FromResult<DotnetSdk>(new DotnetSdk.Compatible(minimum));
            }
        );

        var refusal = await upgrade.Preflight(_appRoot, TestContext.Current.CancellationToken);

        Assert.Null(refusal);
        Assert.Equal([_appRoot], calls);
    }

    private async Task<Finding?> FindProblem(
        Dotnet.CommandResult version,
        Dotnet.CommandResult? installed = null,
        string? directory = null
    )
    {
        var folder = directory ?? _appRoot;
        var sdk = await Dotnet.ProbeSdk(
            folder,
            V8ToV9Upgrade.MinimumSdk,
            (workingDirectory, argument, cancellationToken) =>
            {
                Assert.Equal(folder, workingDirectory);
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
        return V8ToV9Upgrade.SdkProblem(folder, sdk);
    }

    private void WriteApp()
    {
        _workspace.Write(
            "repo/" + AppPaths.Project,
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="Altinn.App.Api" Version="8.7.0" /></ItemGroup>
            </Project>
            """
        );
        _workspace.Write("repo/App/Program.cs", "public static class Program { public static void Main() { } }");
        _workspace.Write("repo/" + AppPaths.Dockerfile, "FROM mcr.microsoft.com/dotnet/sdk:8.0-alpine AS build\n");
    }

    private static Dictionary<string, byte[]> Snapshot(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).ToDictionary(file => file, File.ReadAllBytes);

    private static void AssertRefusedWithoutWrites(UpgradePlan plan, string root, Dictionary<string, byte[]> before)
    {
        Assert.Equal(UpgradeOutcome.Refused, plan.Outcome);
        Assert.NotNull(plan.Problem);
        Assert.False(plan.CanApply);
        Assert.Empty(plan.Steps);
        Assert.Empty(plan.Changes);
        var after = Snapshot(root);
        Assert.Equal(before.Keys.Order(), after.Keys.Order());
        Assert.All(before, file => Assert.Equal(file.Value, after[file.Key]));
    }
}
