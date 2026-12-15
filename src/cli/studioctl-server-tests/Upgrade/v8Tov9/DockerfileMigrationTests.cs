using System.Text;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class DockerfileMigrationTests
{
    [Fact]
    public async Task ImageTagsShareOneProposalWithTheOriginalBytesAndLineNumbers()
    {
        using var app = new TempAppFolder();
        var input = TestApp
            .Empty()
            .WithFile(
                AppPaths.Dockerfile,
                "\uFEFFFROM mcr.microsoft.com/dotnet/sdk:8.0 AS build\r\n\r\nFROM mcr.microsoft.com/dotnet/aspnet:8.0"
            );
        app.WriteRepository(input);
        var token = TestContext.Current.CancellationToken;

        var result = await DockerfileMigration.Plan(app.Context, "net11.0");

        var edit = Assert.IsType<WorkspaceEdit.WriteFile>(Assert.Single(result.Edits));
        Assert.Equal([1, 3], Assert.Single(result.Findings).Evidence.Select(site => site.Line));
        Assert.Equal(input.ReadBytes(AppPaths.Dockerfile), edit.Expected);
        Assert.Equal(edit.Expected, await File.ReadAllBytesAsync(app.App.ResolveOsPath(edit.Path), token));
        var expected =
            "\uFEFFFROM mcr.microsoft.com/dotnet/sdk:11.0-alpine AS build\r\n\r\nFROM mcr.microsoft.com/dotnet/aspnet:11.0-alpine";
        Assert.Equal(Encoding.UTF8.GetBytes(expected), edit.Proposed);

        app.Apply(result);
        Assert.Empty((await DockerfileMigration.Plan(app.Context, "net11.0")).Edits);
    }

    [Fact]
    public async Task MixedLineEndingsArePreservedVerbatim()
    {
        using var app = new TempAppFolder();
        var input = TestApp
            .Empty()
            .WithFile(
                AppPaths.Dockerfile,
                "FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build\nWORKDIR /src\r\nFROM mcr.microsoft.com/dotnet/aspnet:8.0\n"
            );
        app.WriteRepository(input);

        var result = await DockerfileMigration.Plan(app.Context, "net11.0");

        var edit = Assert.IsType<WorkspaceEdit.WriteFile>(Assert.Single(result.Edits));
        Assert.Equal(
            Encoding.UTF8.GetBytes(
                "FROM mcr.microsoft.com/dotnet/sdk:11.0-alpine AS build\nWORKDIR /src\r\nFROM mcr.microsoft.com/dotnet/aspnet:11.0-alpine\n"
            ),
            edit.Proposed
        );
    }
}
