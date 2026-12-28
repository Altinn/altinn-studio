using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using LibGit2Sharp;
using NuGet.Versioning;
using TestAppFolder = Studioctl.Tests.Upgrade.AppFolder;

namespace Studioctl.Tests.Studioctl;

internal static class UpgradeCheckout
{
    public static Task<DotnetSdk> CompatibleSdk(string _, NuGetVersion minimum, CancellationToken __) =>
        Task.FromResult<DotnetSdk>(new DotnetSdk.Compatible(minimum));

    public static TestApp OfflineSourceApp() =>
        TestApp
            .MinimalV8()
            .WithFile(
                AppPaths.Project,
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup><ProjectReference Include="../Library/Altinn.App.Api.csproj"/></ItemGroup>
                </Project>
                """
            )
            .WithFile(
                "Library/Altinn.App.Api.csproj",
                """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>"""
            )
            .WithFile("Library/Features.cs", "namespace Altinn.App.Core.Features { public sealed class Feature { } }")
            .WithFile("NuGet.Config", "<configuration><packageSources><clear/></packageSources></configuration>");

    public static void CommitEverything(TestAppFolder app)
    {
        Repository.Init(app.Root);
        using var repository = new Repository(app.Root);
        Commands.Stage(repository, "*");
        var author = new Signature("studioctl tests", "tests@example.com", DateTimeOffset.UnixEpoch);
        repository.Commit("fixture", author, author);
    }
}
