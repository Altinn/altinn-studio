using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

/// <summary>
/// The v9 upgrade moves an app's Dockerfile to the forms app base images of the line its files give, and leaves a
/// stage on Microsoft's Alpine image when it runs what the base image cannot. The cases are those of the apps in
/// production and tt02.
/// </summary>
public sealed class FormsAppBaseImagesTests
{
    private const string Id = "project.dockerfile";

    private const string V9Project = """
        <Project Sdk="Microsoft.NET.Sdk.Web">
          <PropertyGroup>
            <TargetFramework>net11.0</TargetFramework>
          </PropertyGroup>
          <ItemGroup>
            <PackageReference Include="Altinn.App.Api" Version="9.0.0" />
          </ItemGroup>
        </Project>
        """;

    private static readonly string _template = StudioDockerfiles.V8Template.Dockerfile.Content.Value;
    private static readonly string _templateIgnore = StudioDockerfiles.V8Template.Dockerignore.Content.Value;

    private static TestApp App(string dockerfile, string? dockerignore = null, string project = V9Project)
    {
        var app = TestApp.Empty().WithFile(AppPaths.Project, project).WithFile(AppPaths.Dockerfile, dockerfile);
        return dockerignore is null ? app : app.WithFile(AppPaths.Dockerignore, dockerignore);
    }

    private static Task<UpgradeRun> Run(TestApp app) => UpgradeRun.Of(app, V8ToV9Upgrade.Dockerfile());

    private static Finding Single(UpgradeRun run, string code) =>
        Assert.Single(run.Step(Id).Findings, finding => finding.Code == code);

    // The upgrade lists it last, and the engine runs it after every migration that edits a file the description of the
    // app is read from or the Dockerfile.
    [Fact]
    public void ItRunsOnTheAppAsTheUpgradeLeavesIt()
    {
        var graph = MigrationGraph.Build(new V8ToV9Upgrade().Migrations());
        var last = graph.Migrations.Count - 1;
        ValueList<FilePattern> read =
        [
            .. AppInput.Files.Select(files => files.Pattern),
            new FilePattern(AppPaths.Dockerfile),
        ];

        var editors = graph
            .Migrations.Take(last)
            .Where(migration => migration.Edits.Any(edited => read.Any(pattern => pattern.Overlaps(edited.Pattern))))
            .Select(migration => migration.Id)
            .ToList();

        Assert.Equal(Id, graph.Migrations[last].Id);
        Assert.Contains("project.framework", editors);
        Assert.Contains("project.assemblyName", editors);
        Assert.Equal(editors, graph.WaitsFor(last).Select(wait => graph.Migrations[wait.Migration].Id));
    }

    [Fact]
    public async Task TheV8TemplatesDockerfileAndDockerignoreAreRemoved()
    {
        var run = await Run(App(_template, _templateIgnore));

        Assert.False(run.Has(AppPaths.Dockerfile));
        Assert.False(run.Has(AppPaths.Dockerignore));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        var removed = Assert.Single(step.Findings);
        Assert.Equal((FindingKind.Changed, "project.dockerfileRemoved"), (removed.Kind, removed.Code));
        Assert.Contains("on 9-11.0", removed.Message, StringComparison.Ordinal);
    }

    // The upgrade leaves an index page it cannot move for a person to finish, and the page still loads the app
    // frontend of v8. The Dockerfile moves to the line all the same.
    [Fact]
    public async Task AnIndexPageThatLoadsTheAppFrontendOfV8DoesNotChangeTheLine()
    {
        var run = await Run(
            App(_template, _templateIgnore)
                .WithFile(
                    AppPaths.Index,
                    "<script src=\"https://altinncdn.no/toolkits/altinn-app-frontend/4/altinn-app-frontend.js\"></script>"
                )
        );

        Assert.IsType<AppDescription.FormsApp.Inconsistent>(run.Result.Description);
        Assert.False(run.Has(AppPaths.Dockerfile));
        Assert.Contains("on 9-11.0", Single(run, "project.dockerfileRemoved").Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StudiosDefaultIsRemoved()
    {
        var studioDefault = Assert.IsType<StudioDockerfiles.Pair>(StudioDockerfiles.Default(Line()));

        var run = await Run(
            App(studioDefault.Dockerfile.Content.Value, studioDefault.Dockerignore.Content.Value)
                .WithFile(AppPaths.BuildPropsName, "<Project />")
        );

        Assert.False(run.Has(AppPaths.Dockerfile));
        Assert.False(run.Has(AppPaths.Dockerignore));
    }

    [Fact]
    public async Task ADockerfileWithoutADockerignoreIsRemoved()
    {
        var run = await Run(App(_template));

        Assert.False(run.Has(AppPaths.Dockerfile));
        Assert.Contains("Removed the Dockerfile:", Single(run, "project.dockerfileRemoved").Message);
    }

    // The template's Dockerfile copies App and no more, and Studio's default copies the repository.
    [Theory]
    [InlineData(AppPaths.BuildPropsName)]
    [InlineData(AppPaths.PackagesPropsName)]
    [InlineData("NuGet.Config")]
    public async Task TheTemplatesDockerfileIsKeptWhenTheDefaultWouldCopyMoreBuildFiles(string file)
    {
        var run = await Run(App(_template, _templateIgnore).WithFile(file, "<Project />"));

        Assert.Contains(
            "FROM ghcr.io/altinn/altinn-studio/forms-app-dotnet:9-11.0 AS final",
            run.Text(AppPaths.Dockerfile)
        );
        Assert.True(run.Has(AppPaths.Dockerignore));
        Assert.Equal(
            "Kept the Dockerfile, since it differs from Studio's default at WORKDIR /App.",
            Single(run, "project.dockerfileKept").Message
        );
    }

    [Fact]
    public async Task ADockerfileThatDiffersFromTheDefaultIsKept()
    {
        var run = await Run(App(_template.Replace("USER dotnet", "ENV TZ=Europe/Oslo\nUSER dotnet"), _templateIgnore));

        var dockerfile = run.Text(AppPaths.Dockerfile);
        Assert.Contains("ENV TZ=Europe/Oslo", dockerfile, StringComparison.Ordinal);
        Assert.Contains("FROM ghcr.io/altinn/altinn-studio/forms-app-dotnet:9-11.0 AS final", dockerfile);
        Assert.DoesNotContain("USER dotnet", dockerfile, StringComparison.Ordinal);
        Assert.True(run.Has(AppPaths.Dockerignore));
        Assert.Equal(
            "Kept the Dockerfile, since it differs from Studio's default at ENV TZ=Europe/Oslo.",
            Single(run, "project.dockerfileKept").Message
        );
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
    }

    [Fact]
    public async Task ADockerfileIsKeptWhenItsDockerignoreDiffers()
    {
        var run = await Run(App(_template, _templateIgnore + "\nbom.json\n"));

        Assert.True(run.Has(AppPaths.Dockerfile));
        Assert.True(run.Has(AppPaths.Dockerignore));
        Assert.EndsWith("at its .dockerignore.", Single(run, "project.dockerfileKept").Message);
    }

    [Fact]
    public async Task TheTemplateOnTheBaseImagesLosesWhatTheyDoInstead()
    {
        var run = await Run(App(_template.Replace("RUN mkdir /tmp/logtelemetry", "RUN mkdir /tmp/other")));

        Assert.Equal(
            """
            FROM ghcr.io/altinn/altinn-studio/forms-app-dotnet-build:9-11.0 AS build
            WORKDIR /App

            COPY /App/App.csproj .
            RUN dotnet restore App.csproj

            COPY /App .

            RUN dotnet publish App.csproj --configuration Release --output /app_output

            FROM mcr.microsoft.com/dotnet/aspnet:11.0-alpine AS final
            EXPOSE 5005
            WORKDIR /App
            COPY --from=build /app_output .
            ENV ASPNETCORE_URLS=

            # setup the user and group
            # busybox doesn't include longopts, so the options are roughly
            # -g --gid
            # -u --uid
            # -G --group
            # -D --disable-password
            # -s --shell
            RUN addgroup -g 3000 dotnet && adduser -u 1000 -G dotnet -D -s /bin/false dotnet

            # Add globalization timezone support
            RUN apk add --no-cache icu-libs icu-data-full tzdata
            ENV DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false

            USER dotnet
            RUN mkdir /tmp/other

            ENTRYPOINT ["dotnet", "Altinn.Application.dll"]
            """.ReplaceLineEndings("\n"),
            run.Text(AppPaths.Dockerfile).TrimEnd('\n')
        );
        var stays = Single(run, "project.runtimeStageOnAlpine");
        Assert.Equal(FindingKind.Manual, stays.Kind);
        Assert.Contains("RUN mkdir /tmp/other", stays.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(run.Step(Id).Findings, finding => finding.Code == "project.dockerfileKept");
    }

    [Fact]
    public async Task AnAppKeepsWhatItOwns()
    {
        var run = await Run(
            App(
                """
                FROM mcr.microsoft.com/dotnet/sdk:8.0-alpine@sha256:b3b30660074659c3f41373d7a3d6f2512b79453b017c0754693215eb64854745 AS build
                WORKDIR /
                COPY /App ./App
                RUN dotnet build App.csproj -c Release -o /app_output

                FROM node:lts-alpine3.21 AS frontend_build
                RUN npm ci

                FROM mcr.microsoft.com/dotnet/aspnet:8.0-alpine@sha256:f7c13dc6c0bfc8f988a3677b739296c95794557ddd0e62e315eae8fc3aa505c1 AS final
                 # Add globalization timezone support
                RUN apk add --no-cache icu-data-full icu-libs tzdata
                ENV TZ=Europe/Oslo
                WORKDIR /app
                COPY --from=build /app_output .
                COPY --from=frontend_build /frontend/dist /app/wwwroot
                RUN addgroup -g 3000 dotnet && adduser -u 0848 -G dotnet -D -s /bin/false dotnet
                USER dotnet
                RUN printenv
                ENTRYPOINT ["dotnet", "Altinn.App.dll"]
                """
            )
        );

        Assert.Equal(
            """
            FROM ghcr.io/altinn/altinn-studio/forms-app-dotnet-build:9-11.0 AS build
            WORKDIR /
            COPY /App ./App
            RUN dotnet build App.csproj -c Release -o /app_output

            FROM node:lts-alpine3.21 AS frontend_build
            RUN npm ci

            FROM ghcr.io/altinn/altinn-studio/forms-app-dotnet:9-11.0 AS final
            ENV TZ=Europe/Oslo
            WORKDIR /app
            COPY --from=build /app_output .
            COPY --from=frontend_build /frontend/dist /app/wwwroot
            ENTRYPOINT ["dotnet", "Altinn.App.dll"]
            """,
            run.Text(AppPaths.Dockerfile)
        );
        Assert.Contains("printenv", Single(run, "project.printenvRemoved").Message, StringComparison.Ordinal);
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Contains("WORKDIR /", Single(run, "project.dockerfileKept").Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABuildStageThatInstallsNpmGetsItFromApt()
    {
        var run = await Run(
            App(
                """
                FROM mcr.microsoft.com/dotnet/sdk:8.0-alpine AS build
                WORKDIR /App
                RUN apk add --no-cache npm
                RUN dotnet publish App.csproj --configuration Release --output /app_output

                FROM mcr.microsoft.com/dotnet/aspnet:8.0-alpine AS final
                COPY --from=build /app_output .
                ENTRYPOINT ["dotnet", "Altinn.Application.dll"]
                """
            )
        );

        var dockerfile = run.Text(AppPaths.Dockerfile);
        Assert.Contains(
            "\nRUN apt-get update && apt-get install --yes --no-install-recommends npm && rm -rf /var/lib/apt/lists/*\n",
            dockerfile,
            StringComparison.Ordinal
        );
        Assert.StartsWith("FROM ghcr.io/altinn/altinn-studio/forms-app-dotnet-build:9-11.0 AS build", dockerfile);
        Assert.Equal(FindingKind.Changed, Single(run, "project.npmFromApt").Kind);
        // Without ICU before, the app formats with real cultures now, which the report says.
        Assert.Equal(FindingKind.Info, Single(run, "project.icu").Kind);
    }

    [Fact]
    public async Task ABuildStageWithOtherPackagesStaysOnAlpine()
    {
        var run = await Run(
            App(
                """
                FROM mcr.microsoft.com/dotnet/sdk:8.0-alpine AS build
                RUN apk add --no-cache npm python3
                RUN dotnet publish App.csproj --configuration Release --output /app_output

                FROM mcr.microsoft.com/dotnet/aspnet:8.0-alpine AS final
                COPY --from=build /app_output .
                ENTRYPOINT ["dotnet", "Altinn.Application.dll"]
                """
            )
        );

        var dockerfile = run.Text(AppPaths.Dockerfile);
        Assert.StartsWith(
            "FROM mcr.microsoft.com/dotnet/sdk:11.0-alpine AS build\nRUN apk add --no-cache npm python3",
            dockerfile
        );
        Assert.Contains("FROM ghcr.io/altinn/altinn-studio/forms-app-dotnet:9-11.0 AS final", dockerfile);
        var stays = Single(run, "project.buildStageOnAlpine");
        Assert.Equal(FindingKind.Warning, stays.Kind);
        Assert.Contains("python3", stays.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("RUN apk add --no-cache socat")]
    [InlineData("RUN apk add --no-cache fontconfig ttf-liberation ttf-dejavu && fc-cache -fv")]
    public async Task ALastStageThatInstallsOtherPackagesStaysOnAlpine(string instruction)
    {
        var dockerfile = $"""
            FROM mcr.microsoft.com/dotnet/sdk:8.0-alpine AS build
            RUN dotnet publish App.csproj --configuration Release --output /app_output

            FROM mcr.microsoft.com/dotnet/aspnet:8.0-alpine AS final
            COPY --from=build /app_output .
            USER dotnet
            {instruction}
            """;

        var run = await Run(App(dockerfile));

        Assert.Equal(
            dockerfile
                .Replace(
                    "mcr.microsoft.com/dotnet/sdk:8.0-alpine",
                    "ghcr.io/altinn/altinn-studio/forms-app-dotnet-build:9-11.0",
                    StringComparison.Ordinal
                )
                .Replace("aspnet:8.0-alpine", "aspnet:11.0-alpine", StringComparison.Ordinal),
            run.Text(AppPaths.Dockerfile)
        );
        Assert.Equal(StepStatus.Manual, run.Step(Id).Status);
        Assert.Contains(instruction, Single(run, "project.runtimeStageOnAlpine").Message, StringComparison.Ordinal);
        Assert.Equal(FindingKind.Changed, Single(run, "project.buildImage").Kind);
    }

    // Studio has a default only for a line it has images for. An app whose files give no line, or the line of a v8
    // package, keeps its Dockerfile on Microsoft's images, at the .NET version of v9.
    [Theory]
    [InlineData("<TargetFrameworks>net11.0</TargetFrameworks>", "9.0.0")]
    [InlineData("<TargetFramework>net11.0</TargetFramework>", "9.*")]
    [InlineData("<TargetFramework>net11.0</TargetFramework>", "8.7.0")]
    public async Task WithoutALineTheDockerfileStaysOnMicrosoftsImages(string framework, string version)
    {
        var project = V9Project
            .Replace("<TargetFramework>net11.0</TargetFramework>", framework, StringComparison.Ordinal)
            .Replace("9.0.0", version, StringComparison.Ordinal);

        var run = await Run(App(_template, _templateIgnore, project));

        var dockerfile = run.Text(AppPaths.Dockerfile);
        Assert.StartsWith("FROM mcr.microsoft.com/dotnet/sdk:11.0-alpine AS build", dockerfile);
        Assert.Contains("FROM mcr.microsoft.com/dotnet/aspnet:11.0-alpine AS final", dockerfile);
        Assert.True(run.Has(AppPaths.Dockerignore));
        Assert.Equal(
            ["project.imageTagUpdated", "project.dockerfileOnDotnetImages"],
            run.Step(Id).Findings.Select(finding => finding.Code)
        );
    }

    [Fact]
    public async Task ADockerfileWithoutDotnetBaseImagesAsksForManualFollowUp()
    {
        const string dockerfile = "FROM alpine:3.19\nCMD [\"echo\", \"hi\"]\n";

        var run = await Run(App(dockerfile));

        Assert.Equal(dockerfile, run.Text(AppPaths.Dockerfile));
        Assert.Equal(StepStatus.Manual, run.Step(Id).Status);
        Assert.Equal(FindingKind.Manual, Single(run, "project.noDotnetImage").Kind);
    }

    [Fact]
    public async Task AnAppWithoutADockerfileIsLeftAlone()
    {
        var run = await Run(TestApp.Empty().WithFile(AppPaths.Project, V9Project));

        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Empty(step.ChangedFiles);
        Assert.Empty(step.Findings);
    }

    // Studio builds an app whose only Dockerfile is in App with that one, from App.
    [Fact]
    public async Task ADockerfileInTheAppFolderIsLeftForAPersonToMove()
    {
        var nested = _template
            .Replace("COPY /App/App.csproj .", "COPY App.csproj .")
            .Replace("COPY /App .", "COPY . .");
        var run = await Run(TestApp.Empty().WithFile(AppPaths.Project, V9Project).WithFile("App/Dockerfile", nested));

        Assert.Equal(nested, run.Text("App/Dockerfile"));
        Assert.False(run.Has(AppPaths.Dockerfile));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Manual, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal((FindingKind.Manual, "project.dockerfileInAppFolder"), (finding.Kind, finding.Code));
        Assert.Equal(
            "Studio builds the app with App/Dockerfile, whose images the upgrade doesn't move, and an older SDK can't "
                + "build the app for .NET 11.0. Build on ghcr.io/altinn/altinn-studio/forms-app-dotnet-build:9-11.0 and run "
                + "on ghcr.io/altinn/altinn-studio/forms-app-dotnet:9-11.0, or remove it so that Studio builds the app with "
                + "its default.",
            finding.Message
        );
    }

    [Fact]
    public async Task ADockerfileInTheAppFolderOnTheBaseImagesIsLeftAlone()
    {
        var nested =
            "FROM ghcr.io/altinn/altinn-studio/forms-app-dotnet-build:9-11.0 AS build\n"
            + "RUN dotnet publish App.csproj --output /app_output\n"
            + "FROM ghcr.io/altinn/altinn-studio/forms-app-dotnet:9-11.0 AS final\n"
            + "COPY --from=build /app_output .\n";
        var run = await Run(TestApp.Empty().WithFile(AppPaths.Project, V9Project).WithFile("App/Dockerfile", nested));

        Assert.Empty(run.Step(Id).Findings);
    }

    [Theory]
    [InlineData("docker-compose.yml", "services:\n  app:\n    build: .\n")]
    [InlineData("compose.yaml", "services:\n  app:\n    build:\n      context: .\n      dockerfile: Dockerfile\n")]
    [InlineData("docker-compose.override.yml", "services:\n  app:\n    build:\n      context: ${CONTEXT}\n")]
    public async Task TheTemplatesDockerfileIsKeptOnTheBaseImagesWhenComposeBuildsWithIt(string compose, string yaml)
    {
        var run = await Run(App(_template, _templateIgnore).WithFile(compose, yaml));

        var dockerfile = run.Text(AppPaths.Dockerfile);
        Assert.Contains("FROM ghcr.io/altinn/altinn-studio/forms-app-dotnet-build:9-11.0 AS build", dockerfile);
        Assert.Contains("FROM ghcr.io/altinn/altinn-studio/forms-app-dotnet:9-11.0 AS final", dockerfile);
        Assert.True(run.Has(AppPaths.Dockerignore));
        var kept = Single(run, "project.dockerfileKeptForCompose");
        Assert.Equal(
            $"Kept the Dockerfile, since {compose} builds with it. Studio builds the app on 9-11.0 with its default all "
                + "the same.",
            kept.Message
        );
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
    }

    [Fact]
    public async Task TheTemplatesDockerfileIsRemovedWhenComposeBuildsWithAnother()
    {
        var run = await Run(
            App(_template, _templateIgnore)
                .WithFile("docker-compose.yml", "services:\n  app:\n    build: App\n  db:\n    image: postgres\n")
        );

        Assert.False(run.Has(AppPaths.Dockerfile));
        Assert.Equal(FindingKind.Changed, Single(run, "project.dockerfileRemoved").Kind);
    }

    private static BaseImageLine Line() =>
        Assert.IsType<BaseImageLine>(
            Assert
                .IsType<AppDescription.FormsApp.LibraryV9OrLater>(
                    UpgradeRun.Snapshot(TestApp.Empty().WithFile(AppPaths.Project, V9Project)).Description
                )
                .BaseImageLine
        );
}
