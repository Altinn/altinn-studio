using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.StudioctlServer.Upgrades.Tests.v8Tov9;

namespace Altinn.Studio.StudioctlServer.Upgrades.Tests;

/// <summary>Self-contained source references, with package feeds disabled. Git is optional.</summary>
internal static class UpgradeTestApp
{
    private static readonly TestApp _offlineApp = TestApp
        .MinimalV8()
        .WithFile(
            "App/App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><ProjectReference Include="../Library/Altinn.App.Api.csproj"/></ItemGroup>
            </Project>
            """
        )
        .WithFile(
            "Library/Altinn.App.Api.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>
            """
        )
        .WithFile("Library/Features.cs", "namespace Altinn.App.Core.Features { public sealed class Feature { } }")
        .WithFile("NuGet.Config", "<configuration><packageSources><clear/></packageSources></configuration>")
        .WithFile("Sibling.txt", "before");

    public static void WriteSourceApp(this TempAppFolder app) => app.WriteRepository(_offlineApp);
}
