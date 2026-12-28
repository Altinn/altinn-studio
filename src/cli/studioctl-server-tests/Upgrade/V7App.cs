using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

internal static class V7App
{
    internal const string Settings = "App/appsettings.json";
    internal const string Docker = "FROM mcr.microsoft.com/dotnet/sdk:6.0-alpine AS build";
    internal const string Bpmn = """
        <definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:altinn="http://altinn.no">
          <process><task id="form" altinn:tasktype="data" /></process>
        </definitions>
        """;

    internal static TestApp Project(string items) =>
        TestApp
            .Empty()
            .WithFile(
                AppPaths.Project,
                $"""
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup><TargetFramework>net6.0</TargetFramework><AppVersion>7.2.0</AppVersion></PropertyGroup>
                  <ItemGroup>{items}</ItemGroup>
                </Project>
                """
            );

    internal static string Reference(string package, string? version) =>
        version is null ? "" : $"""<PackageReference Include="{package}" Version="{version}" />""";

    internal static TestApp Source() =>
        Project(Reference("Altinn.App.Api", "7.2.0"))
            .WithFile(AppPaths.Dockerfile, Docker)
            .WithFile(AppPaths.Process, Bpmn)
            .WithFile(Settings, """{"AppSettings":{"RemoveHiddenDataPreview":true}}""");
}
