using System.Text.Json;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.StudioctlServer.Studioctl;
using LibGit2Sharp;
using Microsoft.AspNetCore.Http;
using NuGet.Versioning;
using Studioctl.Tests.UpgradeV2;
using TestAppFolder = Studioctl.Tests.UpgradeV2.AppFolder;
using V2Step = Altinn.Studio.Cli.UpgradeV2.UpgradeStep;

namespace Studioctl.Tests.Studioctl;

public sealed class AppUpgradeEndpointsTests
{
    private static Task<DotnetSdk> CompatibleSdk(string _, NuGetVersion minimum, CancellationToken __) =>
        Task.FromResult<DotnetSdk>(new DotnetSdk.Compatible(minimum));

    private static TestApp OfflineSourceApp() =>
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

    private static void CommitEverything(TestAppFolder app)
    {
        Repository.Init(app.Root);
        using var repository = new Repository(app.Root);
        Commands.Stage(repository, "*");
        var author = new Signature("studioctl tests", "tests@example.com", DateTimeOffset.UnixEpoch);
        repository.Commit("fixture", author, author);
    }

    [Fact]
    public async Task BufferedResponseKeepsTheExistingShapeAndReportsEachDecisionOnce()
    {
        using var app = new TestAppFolder(
            OfflineSourceApp()
                .WithFile(
                    AppPaths.Metadata,
                    """
                    {
                      "dataTypes": [
                        { "id": "form", "taskId": "Task_1" },
                        { "id": "other", "taskId": "Task_2", "taskIds": ["Task_3"] }
                      ]
                    }
                    """
                )
        );
        using var service = new AppUpgradeService(CompatibleSdk);
        var request = new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, false);
        var response = await Endpoints.RunUpgrade(service, request, TestContext.Current.CancellationToken);

        Assert.Equal(StatusCodes.Status200OK, Assert.IsAssignableFrom<IStatusCodeHttpResult>(response).StatusCode);
        var value = Assert.IsAssignableFrom<IValueHttpResult>(response).Value;
        var result = JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web);
        Assert.Equal(3, result.GetProperty("exitCode").GetInt32());
        Assert.Equal("upgrade completed", result.GetProperty("message").GetString());
        Assert.Equal("", result.GetProperty("output").GetString());
        Assert.Equal("", result.GetProperty("error").GetString());

        var steps = result.GetProperty("steps").EnumerateArray().ToArray();
        Assert.NotEmpty(steps);
        foreach (var step in steps)
        {
            Assert.True(step.TryGetProperty("name", out _));
            foreach (var message in step.GetProperty("messages").EnumerateArray())
            {
                Assert.True(message.TryGetProperty("text", out _));
                Assert.True(message.TryGetProperty("status", out _));
            }
        }

        var taskIdsStep = Assert.Single(steps, step => step.GetProperty("name").GetString() == "Data type taskIds");
        var messages = taskIdsStep
            .GetProperty("messages")
            .EnumerateArray()
            .Select(m => (Text: m.GetProperty("text").GetString(), Status: m.GetProperty("status").GetString()))
            .ToArray();
        Assert.Equal(2, messages.Length);
        var converted = Assert.Single(messages, m => m.Status == "OK");
        Assert.Contains("'form'", converted.Text, StringComparison.Ordinal);
        var conflict = Assert.Single(messages, m => m.Status == "TODO");
        Assert.Contains("'other'", conflict.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnavailableSdkReturnsTheOriginalBadRequest()
    {
        using var app = new TestAppFolder(TestApp.Empty().WithFile(AppPaths.Project, "<Project/>"));
        using var service = new AppUpgradeService(
            (_, _, _) => Task.FromResult<DotnetSdk>(new DotnetSdk.StartFailed("SDK unavailable."))
        );
        var request = new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, false);
        var response = await Endpoints.RunUpgrade(service, request, TestContext.Current.CancellationToken);

        Assert.Equal(
            StatusCodes.Status400BadRequest,
            Assert.IsAssignableFrom<IStatusCodeHttpResult>(response).StatusCode
        );
        var value = Assert.IsAssignableFrom<IValueHttpResult>(response).Value;
        var json = JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web);
        Assert.Equal("message", Assert.Single(json.EnumerateObject()).Name);
        Assert.Contains("SDK unavailable", json.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void FallbackMessagesMapEditedCleanAndBlockedSteps()
    {
        var edited = new V2Step(
            "app.launchSettings",
            "Launch settings",
            StepStatus.Completed,
            [],
            ChangedFiles: [AppPath.Parse("App/Properties/launchSettings.json")]
        );
        Assert.Equal(
            new Endpoints.UpgradeMessageResponse("Updated 1 file(s)", "OK"),
            Assert.Single(Endpoints.ToStepResponse(edited).Messages)
        );

        var clean = new V2Step(
            "app.pdfServiceTasks",
            "PDF service tasks",
            StepStatus.Completed,
            [],
            CleanMessage: "No flags remain"
        );
        Assert.Equal(
            new Endpoints.UpgradeMessageResponse("No flags remain", "SKIP"),
            Assert.Single(Endpoints.ToStepResponse(clean).Messages)
        );

        var blockedEmpty = new V2Step("app.blocked", "Blocked migration", StepStatus.Blocked, []);
        var blockedWithFinding = new V2Step(
            "app.blockedReport",
            "Blocked with finding",
            StepStatus.Blocked,
            [Finding.Unchanged("migration.notApplied", "Did not change App/file.json")]
        );
        var projected = Endpoints.ProjectSteps([edited, clean, blockedEmpty, blockedWithFinding]).ToArray();
        Assert.Equal(
            ["Launch settings", "PDF service tasks", "Blocked with finding"],
            projected.Select(step => step.Name)
        );
    }

    [Fact]
    public async Task AllFindingKindsAndEvidenceMapToExpectedWireStatuses()
    {
        var where = new Evidence(AppPath.Parse("App/Program.cs"), Line: 12, Symbol: "Configure");
        var reportAll = new TestMigration(
            "report",
            migration =>
                migration.Runs(run =>
                {
                    run.Report(Finding.Changed("test.changed", "Changed item", [where]));
                    run.Report(Finding.Checked("test.checked", "Checked item", [where]));
                    run.Report(Finding.Unchanged("test.unchanged", "Unchanged item"));
                    run.Report(Finding.Info("test.info", "Info item"));
                    run.Report(Finding.Warning("test.warning", "Warning item", [where]));
                    run.Report(Finding.Manual("test.manual", "Manual item", [where]));
                })
        );
        using var app = new TestAppFolder(Names.App("a.json"));
        using var service = new AppUpgradeService(_ => new TestUpgrade(reportAll));
        var request = new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, AllowDirty: true);

        var serviceResult = await service.RunAsync(request, TestContext.Current.CancellationToken);
        var changedEvidence = Assert.Single(serviceResult.Findings, f => f.Code == "test.changed").Evidence;
        Assert.Equal([where], changedEvidence);

        var response = await Endpoints.RunUpgrade(service, request, TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status200OK, Assert.IsAssignableFrom<IStatusCodeHttpResult>(response).StatusCode);
        var json = JsonSerializer.SerializeToElement(
            Assert.IsAssignableFrom<IValueHttpResult>(response).Value,
            JsonSerializerOptions.Web
        );
        Assert.Equal(3, json.GetProperty("exitCode").GetInt32());
        var step = Assert.Single(json.GetProperty("steps").EnumerateArray());
        var statuses = step.GetProperty("messages")
            .EnumerateArray()
            .Select(m => (m.GetProperty("text").GetString(), m.GetProperty("status").GetString()))
            .ToArray();
        Assert.Equal(
            [
                ("Changed item", "OK"),
                ("Checked item", "OK"),
                ("Unchanged item", "SKIP"),
                ("Info item", "INFO"),
                ("Warning item", "WARN"),
                ("Manual item", "TODO"),
            ],
            statuses
        );
        Assert.Equal(
            new Endpoints.UpgradeMessageResponse("Failed item", "FAIL"),
            Endpoints.ToMessageResponse(Finding.Failed("test.failed", "Failed item"))
        );
    }

    [Fact]
    public async Task VerifyProblemMapsToExitCodeOneAndErrorText()
    {
        using var app = new TestAppFolder(Names.App("a.json"));
        using var service = new AppUpgradeService(_ => new TestUpgrade(Names.Adds("one", Names.A))
        {
            Problem = Finding.Failed("test.verify", "Verification rejected the planned app."),
        });
        var request = new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, AllowDirty: true);

        var response = await Endpoints.RunUpgrade(service, request, TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status200OK, Assert.IsAssignableFrom<IStatusCodeHttpResult>(response).StatusCode);
        var json = JsonSerializer.SerializeToElement(
            Assert.IsAssignableFrom<IValueHttpResult>(response).Value,
            JsonSerializerOptions.Web
        );
        Assert.Equal(1, json.GetProperty("exitCode").GetInt32());
        Assert.Equal("upgrade failed", json.GetProperty("message").GetString());
        Assert.Contains(
            "Verification rejected the planned app.",
            json.GetProperty("error").GetString(),
            StringComparison.Ordinal
        );
        Assert.Equal(Names.None, app.Text("a.json"));
    }

    [Fact]
    public async Task InvalidRequestsAndMissingFolderReturnBadRequest()
    {
        using var service = new AppUpgradeService(CompatibleSdk);
        var missing = Path.Combine(Path.GetTempPath(), "studioctl-missing-" + Guid.NewGuid().ToString("N"));
        var cases = new (AppUpgradeRequest? Request, string ExpectedSubstring)[]
        {
            (null, "request body is required"),
            (new AppUpgradeRequest("", missing, null, false, false), "upgrade kind is required"),
            (new AppUpgradeRequest(UpgradeKinds.V9, "", null, false, false), "projectFolder is required"),
            (new AppUpgradeRequest("unknown", missing, null, false, false), "unsupported upgrade kind: unknown"),
            (new AppUpgradeRequest(UpgradeKinds.V9, missing, null, false, false), "projectFolder does not exist"),
        };

        foreach (var (request, expected) in cases)
        {
            var response = await Endpoints.RunUpgrade(service, request, TestContext.Current.CancellationToken);
            Assert.Equal(
                StatusCodes.Status400BadRequest,
                Assert.IsAssignableFrom<IStatusCodeHttpResult>(response).StatusCode
            );
            var json = JsonSerializer.SerializeToElement(
                Assert.IsAssignableFrom<IValueHttpResult>(response).Value,
                JsonSerializerOptions.Web
            );
            Assert.Contains(expected, json.GetProperty("message").GetString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task LegacyFrontendV4UpgradeRunsOnTheOldEngineAndStagesChanges()
    {
        using var app = new TestAppFolder(
            TestApp
                .Empty()
                .WithFile(AppPaths.Index, """<script src="/altinn-app-frontend/3/altinn-app-frontend.js"></script>""")
                .WithFile("App/config/texts/resource.nb.json", """{"resources":[]}""")
                .WithFile(
                    AppPaths.Metadata,
                    """{"dataTypes":[{"id":"model","taskId":"Task_1","appLogic":{"classRef":"Example.Model"}}]}"""
                )
                .WithFile("App/ui/layouts/Page.json", """{"data":{"layout":[]}}""")
        );
        CommitEverything(app);

        using var service = new AppUpgradeService(CompatibleSdk);
        var request = new AppUpgradeRequest(UpgradeKinds.FrontendV4, app.Root, null, false, AllowDirty: false);
        var response = await Endpoints.RunUpgrade(service, request, TestContext.Current.CancellationToken);

        Assert.Equal(StatusCodes.Status200OK, Assert.IsAssignableFrom<IStatusCodeHttpResult>(response).StatusCode);
        var json = JsonSerializer.SerializeToElement(
            Assert.IsAssignableFrom<IValueHttpResult>(response).Value,
            JsonSerializerOptions.Web
        );
        Assert.Equal(0, json.GetProperty("exitCode").GetInt32());
        Assert.Empty(json.GetProperty("steps").EnumerateArray());
        Assert.Contains("Staging changes", json.GetProperty("output").GetString(), StringComparison.Ordinal);
        Assert.Contains("Staged the", json.GetProperty("output").GetString(), StringComparison.Ordinal);
        Assert.True(File.Exists(app.PathOf("App/ui/form/layouts/Page.json")));
        using var repo = new Repository(app.Root);
        Assert.Equal(FileStatus.NewInIndex, repo.RetrieveStatus("App/ui/form/layouts/Page.json"));
    }

    [Fact]
    public async Task LegacyBackendV8UpgradeRunsOnTheOldEngineAndPreservesUnsupportedExitCode()
    {
        const string project = """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="Altinn.App.Api" Version="9.0.0" /></ItemGroup>
            </Project>
            """;
        using var app = new TestAppFolder(TestApp.Empty().WithFile(AppPaths.Project, project));

        using var service = new AppUpgradeService(CompatibleSdk);
        var request = new AppUpgradeRequest(UpgradeKinds.BackendV8, app.Root, null, false, AllowDirty: true);
        var response = await Endpoints.RunUpgrade(service, request, TestContext.Current.CancellationToken);

        Assert.Equal(StatusCodes.Status200OK, Assert.IsAssignableFrom<IStatusCodeHttpResult>(response).StatusCode);
        var json = JsonSerializer.SerializeToElement(
            Assert.IsAssignableFrom<IValueHttpResult>(response).Value,
            JsonSerializerOptions.Web
        );
        Assert.Equal(2, json.GetProperty("exitCode").GetInt32());
        Assert.Empty(json.GetProperty("steps").EnumerateArray());
        Assert.NotEmpty(json.GetProperty("error").GetString() ?? "");
        Assert.Equal(project, app.Text(AppPaths.Project));
    }

    [Theory]
    [InlineData(
        """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="Altinn.App.Api" Version="7.5.0" /></ItemGroup>
            </Project>
            """,
        "not supported for the v8 to v9 upgrade"
    )]
    [InlineData(
        """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
                <AppVersion>8.11.3</AppVersion>
              </PropertyGroup>
              <ItemGroup><PackageReference Include="Altinn.App.Api" Version="$(AppVersion)" /></ItemGroup>
            </Project>
            """,
        "Review the Altinn.App package references"
    )]
    public async Task V9UnsupportedAndUneditableAppsReturnExitCodeTwoWithNoSteps(
        string project,
        string expectedErrorSubstring
    )
    {
        const string metadata = """{"dataTypes":[{"id":"model","taskId":"Task_1"}]}""";
        using var app = new TestAppFolder(
            TestApp.Empty().WithFile(AppPaths.Project, project).WithFile(AppPaths.Metadata, metadata)
        );
        using var service = new AppUpgradeService(CompatibleSdk);
        var request = new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, AllowDirty: true);

        var response = await Endpoints.RunUpgrade(service, request, TestContext.Current.CancellationToken);

        Assert.Equal(StatusCodes.Status200OK, Assert.IsAssignableFrom<IStatusCodeHttpResult>(response).StatusCode);
        var json = JsonSerializer.SerializeToElement(
            Assert.IsAssignableFrom<IValueHttpResult>(response).Value,
            JsonSerializerOptions.Web
        );
        Assert.Equal(2, json.GetProperty("exitCode").GetInt32());
        Assert.Equal("upgrade failed", json.GetProperty("message").GetString());
        Assert.Equal("", json.GetProperty("output").GetString());
        Assert.Contains(expectedErrorSubstring, json.GetProperty("error").GetString() ?? "", StringComparison.Ordinal);
        Assert.Empty(json.GetProperty("steps").EnumerateArray());
        Assert.Equal(project, app.Text(AppPaths.Project));
        Assert.Equal(metadata, app.Text(AppPaths.Metadata));
    }
}
