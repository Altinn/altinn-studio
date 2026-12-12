using Altinn.Studio.AppUpgrade.Tests.v8Tov9;

namespace Altinn.Studio.AppUpgrade.Tests;

/// <summary>Self-contained source references, with package feeds disabled. Git is optional.</summary>
internal static class UpgradeTestApp
{
    public static void WriteSourceApp(this TempAppFolder app)
    {
        app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><ProjectReference Include="../Library/Altinn.App.Api.csproj"/></ItemGroup>
            </Project>
            """
        );
        app.Write(
            "../Library/Altinn.App.Api.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>
            """
        );
        app.Write("../Library/Features.cs", "namespace Altinn.App.Core.Features { public sealed class Feature { } }");
        app.Write("../NuGet.Config", "<configuration><packageSources><clear/></packageSources></configuration>");
        app.Write("../Dockerfile", "FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build\n");
        app.Write("../Sibling.txt", "before");
        app.Write("Program.cs", "internal static class Program { public static void Main() { } }");
    }
}
