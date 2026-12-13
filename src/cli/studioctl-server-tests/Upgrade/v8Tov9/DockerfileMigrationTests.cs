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

        var result = await DockerfileMigration.Plan(app.Root, "net11.0", token);

        var edit = Assert.Single(result.Edits);
        Assert.Equal([1, 3], Assert.Single(result.Findings).Evidence.Select(site => site.Line));
        Assert.Equal(input.ReadBytes(AppPaths.Dockerfile), edit.Expected);
        Assert.Equal(edit.Expected, await File.ReadAllBytesAsync(edit.Path, token));
        Assert.NotNull(edit.Proposed);
        var expected =
            "FROM mcr.microsoft.com/dotnet/sdk:11.0-alpine AS build\n\nFROM mcr.microsoft.com/dotnet/aspnet:11.0-alpine\n";
        Assert.Equal(expected.ReplaceLineEndings(), Encoding.UTF8.GetString(edit.Proposed));

        FileInstallation.ApplyAll(result.Edits);
        Assert.Empty((await DockerfileMigration.Plan(app.Root, "net11.0", token)).Edits);
    }
}
