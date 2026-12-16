using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Studioctl.Tests.Upgrade;

public sealed class RestoreResultTests
{
    [Fact]
    public void AWarningAboutADowngradeNamesThePackageThatRequiresTheHigherVersion()
    {
        var result = RestoreResult.Read(
            """
            {
              "targets": {
                "net11.0": {
                  "Example/1.0.0": {"type":"package","dependencies":{"Dependency":"[2.1.0, 3.0.0)"}},
                  "Dependency/2.0.0": {"type":"package"}
                }
              },
              "logs":[
                {"level":"Warning","code":"NU1605","libraryId":"dependency","message":"A localized diagnostic"},
                {"level":"Warning","code":"NU1902","message":"An unrelated warning"}
              ]
            }
            """u8.ToArray()
        );

        Assert.Equal(NuGetVersion.Parse("2.1.0"), result.Minimums["dependency"]);
        Assert.Contains("NU1605", result.Error);
        Assert.Contains("Example/1.0.0 requires Dependency [2.1.0, 3.0.0)", result.Error);
        Assert.DoesNotContain("NU1902", result.Error);
    }

    [Fact]
    public async Task EachRestoreStartsWithTheLockFileOfItsSnapshot()
    {
        const string project = """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>
              </PropertyGroup>
            </Project>
            """;
        var app = TestApp
            .Empty()
            .WithFile("NuGet.Config", "<configuration><packageSources><clear /></packageSources></configuration>")
            .WithFile(AppPaths.Project, project);
        var token = TestContext.Current.CancellationToken;
        using var tools = new ToolFolder();
        var path = AppPath.Parse(AppPaths.Project);
        var lockFile = AppPath.Parse("App/packages.lock.json");

        await tools.Use(
            UpgradeRun.Snapshot(app),
            async folder =>
            {
                var restore = await Dotnet.Restore(folder, path, token);
                Assert.Null(restore.Error);
                return Assert.IsType<byte[]>(folder.Read(lockFile));
            },
            token
        );

        var next = app.WithFile(AppPaths.Project, project.Replace("true", "false", StringComparison.Ordinal));
        await tools.Use(
            UpgradeRun.Snapshot(next),
            async folder =>
            {
                var restore = await Dotnet.Restore(folder, path, token);
                Assert.Null(restore.Error);
                Assert.Null(folder.Read(lockFile));
                return restore;
            },
            token
        );
    }
}
