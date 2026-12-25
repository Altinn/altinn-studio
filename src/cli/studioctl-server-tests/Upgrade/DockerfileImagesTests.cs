using System.Text;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V7ToV8;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

public sealed class DockerfileImagesTests
{
    private const string Id = "project.dockerfile";

    // These apps have no project, so the step keeps the Dockerfile on Microsoft's images and says so.
    private const string OnDotnetImages = "project.dockerfileOnDotnetImages";

    private static IEnumerable<Finding> TagFindings(UpgradeStep step) =>
        step.Findings.Where(finding => finding.Code != OnDotnetImages);

    private static Task<UpgradeRun> Run(TestApp app) => UpgradeRun.Of(app, V8ToV9Upgrade.Dockerfile());

    private static Task<UpgradeRun> Run(string dockerfile) =>
        Run(TestApp.Empty().WithFile(AppPaths.Dockerfile, dockerfile));

    [Fact]
    public async Task UpdatesSdkAndRuntimeTagsPreservingBomLineEndingsAndLineNumbers()
    {
        const string input =
            "\uFEFFFROM mcr.microsoft.com/dotnet/sdk:8.0 AS build\r\n\r\nFROM mcr.microsoft.com/dotnet/aspnet:8.0";

        var run = await Run(input);

        var file = run.Result.Find(AppPath.Parse(AppPaths.Dockerfile));
        Assert.NotNull(file);
        Assert.True(file.Content.Bytes.Span.StartsWith(Encoding.UTF8.Preamble));
        Assert.Equal(
            "FROM mcr.microsoft.com/dotnet/sdk:11.0-alpine AS build\r\n\r\nFROM mcr.microsoft.com/dotnet/aspnet:11.0-alpine",
            run.Text(AppPaths.Dockerfile)
        );
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal([AppPath.Parse(AppPaths.Dockerfile)], step.ChangedFiles);
        var finding = Assert.Single(TagFindings(step));
        Assert.Equal((FindingKind.Changed, "project.imageTagUpdated"), (finding.Kind, finding.Code));
        Assert.Equal([1, 3], finding.Evidence.Select(site => site.Line));
    }

    [Fact]
    public async Task ReplacesDigestPinnedTagsAndLeavesOtherStagesAlone()
    {
        const string input = """
            FROM node:22-alpine AS assets
            FROM mcr.microsoft.com/dotnet/sdk:8.0-alpine@sha256:b3b30660 AS build
            WORKDIR /src
            FROM mcr.microsoft.com/dotnet/aspnet:8.0-alpine@sha256:f7c13dc6 AS final
            ENTRYPOINT ["dotnet", "Altinn.Application.dll"]
            """;

        var run = await Run(input);

        Assert.Equal(
            """
            FROM node:22-alpine AS assets
            FROM mcr.microsoft.com/dotnet/sdk:11.0-alpine AS build
            WORKDIR /src
            FROM mcr.microsoft.com/dotnet/aspnet:11.0-alpine AS final
            ENTRYPOINT ["dotnet", "Altinn.Application.dll"]
            """,
            run.Text(AppPaths.Dockerfile)
        );
        var finding = Assert.Single(TagFindings(run.Step(Id)));
        Assert.Equal([2, 4], finding.Evidence.Select(site => site.Line));
    }

    [Fact]
    public async Task LeavesDockerfileAloneWhenTagsAreAlreadyCurrent()
    {
        const string input = """
            FROM mcr.microsoft.com/dotnet/sdk:11.0-alpine AS build
            FROM mcr.microsoft.com/dotnet/aspnet:11.0-alpine AS final
            """;

        var run = await Run(input);

        Assert.Equal(input, run.Text(AppPaths.Dockerfile));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Empty(step.ChangedFiles);
        Assert.Equal(OnDotnetImages, Assert.Single(step.Findings).Code);
    }

    [Fact]
    public async Task AppWithoutDockerfileIsLeftAlone()
    {
        var run = await Run(TestApp.Empty());

        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Empty(step.ChangedFiles);
        Assert.Empty(step.Findings);
    }

    [Fact]
    public async Task DockerfileWithoutDotnetBaseImageAsksForManualFollowUp()
    {
        const string input = """
            FROM alpine:3.25@sha256:deacde40308b959536d03736c06b3d40e090189155a25fe244ec5c606cf9dc2e
            CMD ["echo", "hi"]
            """;

        var run = await Run(input);

        Assert.Equal(input, run.Text(AppPaths.Dockerfile));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Manual, step.Status);
        var finding = Assert.Single(TagFindings(step));
        Assert.Equal((FindingKind.Manual, "project.noDotnetImage"), (finding.Kind, finding.Code));
    }

    [Fact]
    public async Task NonUtf8DockerfileReportsManualReadingProblemAndBlocksMigration()
    {
        var latin1 = Encoding.Latin1.GetBytes("FROM mcr.microsoft.com/dotnet/sdk:8.0 # æ\n");

        var run = await Run(TestApp.Empty().WithFile(AppPaths.Dockerfile, latin1));

        var read = run.Step(Scheduler.ReadingId);
        Assert.Equal(StepStatus.Manual, read.Status);
        Assert.Contains(read.Findings, f => f.Evidence.Any(e => e.Path == AppPath.Parse(AppPaths.Dockerfile)));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Blocked, step.Status);
        Assert.Contains(Scheduler.ReadingId, step.BlockedBy);
    }

    [Fact]
    public async Task Net8ReplacesDigestPinsAndNewerTagsAndLeavesOtherInstructionsAlone()
    {
        const string input = """
            FROM mcr.microsoft.com/dotnet/sdk:8.0-alpine@sha256:1234 AS build
            FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine AS final
            from mcr.microsoft.com/dotnet/sdk:6.0
            FROM --platform=linux/amd64 mcr.microsoft.com/dotnet/sdk:7.0
            """;
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(AppPaths.Dockerfile, input), V7ToV8Upgrade.Dockerfile());
        Assert.Equal(
            """
            FROM mcr.microsoft.com/dotnet/sdk:8.0-alpine AS build
            FROM mcr.microsoft.com/dotnet/aspnet:8.0-alpine AS final
            from mcr.microsoft.com/dotnet/sdk:6.0
            FROM --platform=linux/amd64 mcr.microsoft.com/dotnet/sdk:7.0
            """,
            run.Text(AppPaths.Dockerfile)
        );
    }

    [Fact]
    public async Task Net8LeavesCustomImagesAlone()
    {
        var app = TestApp.Empty().WithFile(AppPaths.Dockerfile, "FROM custom:1");
        var run = await UpgradeRun.Of(app, V7ToV8Upgrade.Dockerfile());
        Assert.Empty(run.Findings);
        Assert.Empty(run.Step(Id).ChangedFiles);
    }
}
