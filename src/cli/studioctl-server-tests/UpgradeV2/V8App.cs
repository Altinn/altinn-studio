using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Studioctl.Tests.UpgradeV2;

/// <summary>
/// What a test of the whole v8-to-v9 upgrade needs for the project to move: a project file on v8, and package sources
/// that publish v9. Every migration after the project one requires it, so without these none of them changes the app.
/// </summary>
internal static class V8App
{
    public static readonly PublishedPackages V9Published = new([
        new PublishedPackage("Altinn.App.Api", [new PublishedVersion(NuGetVersion.Parse("9.0.0"), [])]),
        new PublishedPackage("Altinn.App.Core", [new PublishedVersion(NuGetVersion.Parse("9.0.0"), [])]),
    ]);

    public static TestApp WithV8Project(this TestApp app) =>
        app.WithFile(
            AppPaths.Project,
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.7.0" />
              </ItemGroup>
            </Project>
            """
        );

    /// <summary>The app as the upgrade reads it, with no loaded project and with v9 published.</summary>
    public static AppSnapshot Upgradable(TestApp app) =>
        UpgradeRun.Snapshot(app.WithV8Project()).Given(V8Project.Value, null).Given(V9Packages.Value, V9Published);
}
