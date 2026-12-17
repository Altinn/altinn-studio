using System.IO.Pipelines;
using System.Text.Json;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.StudioctlServer.Studioctl;
using LibGit2Sharp;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Studioctl.Tests.Upgrade;
using static Studioctl.Tests.Studioctl.UpgradeCheckout;
using TestAppFolder = Studioctl.Tests.Upgrade.AppFolder;

namespace Studioctl.Tests.Studioctl;

public sealed class AppUpgradeEndpointsTests
{
    [Fact]
    public async Task StreamsProgressBeforePreflightFinishesAndReportsTheRefusal()
    {
        var token = TestContext.Current.CancellationToken;
        using var app = new TestAppFolder(TestApp.Empty().WithFile(AppPaths.Project, "<Project />"));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var service = new AppUpgradeService(
            async (_, _, cancellation) =>
            {
                await release.Task.WaitAsync(cancellation);
                return new DotnetSdk.StartFailed("SDK unavailable.");
            }
        );
        var request = new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, true);
        var response = await Endpoints.RunUpgrade(service, request, token, "application/x-ndjson");
        var pipe = new Pipe();
        using var reader = new StreamReader(pipe.Reader.AsStream());
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services, RequestAborted = token };
        context.Response.Body = pipe.Writer.AsStream();
        var execution = response.ExecuteAsync(context);
        try
        {
            var line = await reader.ReadLineAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(10), token);
            var progress = JsonSerializer.Deserialize<JsonElement>(Assert.IsType<string>(line)).GetProperty("progress");
            Assert.Equal("service.wait", progress.GetProperty("id").GetString());
            Assert.Equal("Started", progress.GetProperty("state").GetString());
            Assert.False(execution.IsCompleted);
        }
        finally
        {
            release.SetResult();
            await execution;
            await pipe.Writer.CompleteAsync();
        }

        var last = (await reader.ReadToEndAsync(token)).TrimEnd().Split('\n')[^1];
        Assert.Contains(
            "SDK unavailable",
            JsonSerializer.Deserialize<JsonElement>(last).GetProperty("error").GetString()
        );
    }

    [Fact]
    public async Task StreamEndsWithTheOrderedReportAfterTheIndividualChanges()
    {
        var token = TestContext.Current.CancellationToken;
        using var app = new TestAppFolder(Names.App("a.json"));
        using var service = new AppUpgradeService(_ => new TestUpgrade(
            Names.Adds("one", Names.A),
            Names.Adds("two", Names.A)
        ));
        var request = new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, true, IncludeReport: true);
        var response = await Endpoints.RunUpgrade(service, request, token, "application/x-ndjson");
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services, RequestAborted = token };
        await using var body = new MemoryStream();
        context.Response.Body = body;
        await response.ExecuteAsync(context);
        Assert.Equal("application/x-ndjson", context.Response.ContentType);
        body.Position = 0;
        using var reader = new StreamReader(body);
        var events = (await reader.ReadToEndAsync(token))
            .TrimEnd()
            .Split('\n')
            .Select(line => JsonSerializer.Deserialize<JsonElement>(line))
            .ToArray();
        var result = events[^1].GetProperty("result");
        Assert.Equal(0, result.GetProperty("exitCode").GetInt32());
        var completed = Assert.Single(
            events[..^1].Select(e => e.GetProperty("progress")),
            e => e.GetProperty("id").GetString() == "one" && e.GetProperty("state").GetString() == "Completed"
        );
        var step = completed.GetProperty("step");
        Assert.Equal("OK", step.GetProperty("messages")[0].GetProperty("status").GetString());
        Assert.True(JsonElement.DeepEquals(step, result.GetProperty("steps")[0]));
        var report = result.GetProperty("report");
        Assert.False(report.GetProperty("staged").GetBoolean());
        var change = Assert.Single(report.GetProperty("changes").EnumerateArray());
        Assert.True(change.GetProperty("applied").GetBoolean());
        Assert.Equal("a.json", change.GetProperty("path").GetString());
        Assert.Equal(
            ["The one", "The two"],
            change.GetProperty("steps").EnumerateArray().Select(label => label.GetString())
        );
    }

    [Fact]
    public async Task PreviewReturnsTheVerifiedChangesWithoutWritingTheCheckoutOrIndex()
    {
        using var app = new TestAppFolder(V7App.Source());
        CommitEverything(app);
        var token = TestContext.Current.CancellationToken;
        using var service = new AppUpgradeService();
        var request = new AppUpgradeRequest(null, app.Root, null, false, false);
        var index = Path.Combine(app.Root, ".git", "index");
        var before = await File.ReadAllBytesAsync(index, token);
        var response = await Endpoints.PreviewUpgrade(service, request, token);
        var value = Assert.IsAssignableFrom<IValueHttpResult>(response).Value;
        var result = JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web);
        Assert.Equal("upgrade preview completed", result.GetProperty("message").GetString());
        var report = result.GetProperty("report");

        Assert.Equal(UpgradeKinds.BackendV8, report.GetProperty("kind").GetString());
        Assert.Equal("Completed", report.GetProperty("outcome").GetString());
        Assert.Equal("7.2.0", report.GetProperty("sourceVersion").GetString());
        Assert.Equal("8.7.0", report.GetProperty("targetVersion").GetString());
        Assert.True(report.GetProperty("dryRun").GetBoolean());
        Assert.False(report.GetProperty("staged").GetBoolean());
        var changes = report.GetProperty("changes").EnumerateArray().ToArray();
        Assert.All(changes, change => Assert.False(change.GetProperty("applied").GetBoolean()));
        var project = Assert.Single(changes, c => c.GetProperty("path").GetString() == AppPaths.Project);
        Assert.Equal("Replace", project.GetProperty("operation").GetString());
        var labels = project.GetProperty("steps").EnumerateArray().Select(label => label.GetString()).ToArray();
        Assert.Contains("Altinn.App packages", labels);
        Assert.Contains("net8.0", labels);
        var dockerfile = Assert.Single(changes, c => c.GetProperty("path").GetString() == AppPaths.Dockerfile);
        Assert.Equal(".NET base images", Assert.Single(dockerfile.GetProperty("steps").EnumerateArray()).GetString());
        Assert.Equal(before, await File.ReadAllBytesAsync(index, token));
        using var repo = new Repository(app.Root);
        Assert.False(repo.RetrieveStatus().IsDirty);
    }

    [Fact]
    public async Task PreviewPreservesTheDirtyCheckoutRefusalAsAStructuredFinding()
    {
        using var app = new TestAppFolder(V7App.Source());
        CommitEverything(app);
        app.Write("local.txt", "local");
        using var service = new AppUpgradeService();
        var request = new AppUpgradeRequest(null, app.Root, null, false, false);
        var response = await Endpoints.PreviewUpgrade(service, request, TestContext.Current.CancellationToken);

        Assert.Equal(StatusCodes.Status200OK, Assert.IsAssignableFrom<IStatusCodeHttpResult>(response).StatusCode);
        var value = Assert.IsAssignableFrom<IValueHttpResult>(response).Value;
        var result = JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web);
        Assert.Equal(1, result.GetProperty("exitCode").GetInt32());
        var report = result.GetProperty("report");
        Assert.Equal("Refused", report.GetProperty("outcome").GetString());
        Assert.Empty(report.GetProperty("changes").EnumerateArray());
        var finding = Assert.Single(report.GetProperty("findings").EnumerateArray());
        Assert.Equal("checkout.dirty", finding.GetProperty("code").GetString());
        Assert.Equal("Failed", finding.GetProperty("kind").GetString());
        Assert.Equal("local", app.Text("local.txt"));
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
        Assert.False(result.TryGetProperty("output", out _));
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
    public void MessageIncludesEachLocationAndOmitsMissingDetails()
    {
        var finding = Finding.Manual(
            "test.removed",
            "Replace the removed API. Found at:",
            [
                new Evidence(AppPath.Parse("App/Program.cs"), 12, "Configure"),
                new Evidence(AppPath.Parse("App/App.csproj")),
            ]
        );
        var message = JsonSerializer.SerializeToElement(
            UpgradeMessageResponse.From(finding),
            JsonSerializerOptions.Web
        );

        Assert.Equal(finding.Message, message.GetProperty("text").GetString());
        Assert.Collection(
            message.GetProperty("evidence").EnumerateArray(),
            use =>
            {
                Assert.Equal("App/Program.cs", use.GetProperty("path").GetString());
                Assert.Equal(12, use.GetProperty("line").GetInt32());
                Assert.Equal("Configure", use.GetProperty("symbol").GetString());
            },
            project =>
            {
                Assert.Equal("App/App.csproj", project.GetProperty("path").GetString());
                Assert.False(project.TryGetProperty("line", out _));
                Assert.False(project.TryGetProperty("symbol", out _));
            }
        );

        var clean = UpgradeMessageResponse.From(Finding.Checked("test.clean", "Checked"));
        Assert.False(
            JsonSerializer.SerializeToElement(clean, JsonSerializerOptions.Web).TryGetProperty("evidence", out _)
        );
    }

    [Fact]
    public void FallbackMessagesMapEditedCleanAndBlockedSteps()
    {
        var edited = new UpgradeStep(
            "app.launchSettings",
            "Launch settings",
            StepStatus.Completed,
            [],
            ChangedFiles: [AppPath.Parse("App/Properties/launchSettings.json")]
        );
        Assert.Equal(
            new UpgradeMessageResponse("Updated 1 file(s)", "OK"),
            Assert.Single(Endpoints.ToStepResponse(edited).Messages)
        );

        var clean = new UpgradeStep(
            "app.pdfServiceTasks",
            "PDF service tasks",
            StepStatus.Completed,
            [],
            CleanMessage: "No flags remain"
        );
        Assert.Equal(
            new UpgradeMessageResponse("No flags remain", "SKIP"),
            Assert.Single(Endpoints.ToStepResponse(clean).Messages)
        );

        var blockedEmpty = new UpgradeStep("app.blocked", "Blocked migration", StepStatus.Blocked, []);
        var blockedWithFinding = new UpgradeStep(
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

    [Theory]
    [InlineData(UpgradeKinds.V9)]
    [InlineData(null)]
    public async Task BlockedMigrationsNameTheirOriginalBlockerAndTheCommandToRunAgain(string? kind)
    {
        var manual = new TestMigration(
            "layouts",
            migration => migration.Runs(run => run.Report(Finding.Manual("test.manual", "Fix the layout.")))
        );
        var move = new TestMigration(
            "move",
            migration =>
            {
                migration.Requires("layouts");
                migration.Edits(Names.A);
                migration.Runs(_ => { });
            }
        );
        var process = new TestMigration(
            "process",
            migration =>
            {
                migration.Requires("move");
                migration.Edits(Names.A);
                migration.Runs(_ => { });
            }
        );
        using var app = new TestAppFolder(
            V7App.Project(V7App.Reference("Altinn.App.Api.Experimental", "8.11.3-pr.1")).WithFile("a.json", Names.None)
        );
        using var service = new AppUpgradeService(_ => new TestUpgrade(manual, move, process));
        var request = new AppUpgradeRequest(kind, app.Root, null, false, AllowDirty: true, IncludeReport: true);

        var result = await service.RunAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(3, result.ExitCode);
        var report = Assert.IsType<AppUpgradeReport>(result.Report);
        Assert.True(report.Retry);
        Assert.Equal("8.11.3-pr.1", report.SourceVersion);
        Assert.Equal("9", report.TargetVersion);
        Assert.Equal(["layouts"], report.BlockedBy);
        var issue = Assert.Single(report.Findings);
        Assert.Equal("layouts", issue.StepId);
        Assert.Equal("test.manual", issue.Code);
        Assert.Contains("will not build", result.Message);
        Assert.Contains("studioctl app upgrade v9", result.Message);
        var step = Assert.Single(Endpoints.ProjectSteps(result), step => step.Name == "Blocked migrations");
        var message = Assert.Single(step.Messages);
        Assert.Equal("TODO", message.Status);
        Assert.Equal(
            "Finish 'The layouts' to unblock the following migrations.\n  - The move\n  - The process",
            message.Text
        );
    }

    [Fact]
    public async Task RepeatedFindingsKeepEveryDistinctLocationAndTheBlockingStep()
    {
        var first = new Evidence(AppPath.Parse("a.json"));
        var second = new Evidence(AppPath.Parse("b.json"));
        var left = new TestMigration(
            "left",
            migration => migration.Runs(run => run.Report(Finding.Manual("test.layout", "Fix the layout.", [first])))
        );
        var right = new TestMigration(
            "right",
            migration =>
                migration.Runs(run => run.Report(Finding.Manual("test.layout", "Fix the layout.", [first, second])))
        );
        var dependent = new TestMigration(
            "dependent",
            migration =>
            {
                migration.Requires("right");
                migration.Edits(Names.A);
                migration.Runs(_ => { });
            }
        );
        using var app = new TestAppFolder(Names.App("a.json", "b.json"));
        using var service = new AppUpgradeService(_ => new TestUpgrade(left, right, dependent));
        var request = new AppUpgradeRequest(UpgradeKinds.V9, app.Root, null, false, true, IncludeReport: true);
        var result = await service.RunAsync(request, TestContext.Current.CancellationToken);

        var report = Assert.IsType<AppUpgradeReport>(result.Report);
        var issue = Assert.Single(report.Findings);
        Assert.Equal("right", issue.StepId);
        Assert.Equal(["a.json", "b.json"], issue.Evidence.Select(e => e.Path));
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
                    run.Report(Finding.Changed("test.grant", "Check this grant", [where], needsReview: true));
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

        var serviceResult = await service.RunAsync(
            request with
            {
                IncludeReport = true,
            },
            TestContext.Current.CancellationToken
        );
        var report = Assert.IsType<AppUpgradeReport>(serviceResult.Report);
        Assert.Equal(["Warning", "Warning", "Manual"], report.Findings.Select(f => f.Kind));
        Assert.Equal("test.grant", report.Findings[0].Code);
        Assert.All(
            report.Findings,
            f =>
                Assert.Equal(
                    new AppUpgradeReport.Location("App/Program.cs", 12, "Configure"),
                    Assert.Single(f.Evidence)
                )
        );
        var changedEvidence = Assert
            .Single(serviceResult.Steps.SelectMany(s => s.Findings), f => f.Code == "test.changed")
            .Evidence;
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
                ("Check this grant", "OK"),
                ("Checked item", "OK"),
                ("Unchanged item", "SKIP"),
                ("Info item", "INFO"),
                ("Warning item", "WARN"),
                ("Manual item", "TODO"),
            ],
            statuses
        );
        Assert.Equal(
            new UpgradeMessageResponse("Failed item", "FAIL"),
            UpgradeMessageResponse.From(Finding.Failed("test.failed", "Failed item"))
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
            (new AppUpgradeRequest("", missing, null, false, false), "unsupported upgrade kind"),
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
    public async Task FrontendV4ReportsMigrationsAndStagingAsSteps()
    {
        using var app = new TestAppFolder(Frontend3App.Source());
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
        Assert.False(json.TryGetProperty("output", out _));
        Assert.Equal("", json.GetProperty("error").GetString());
        var steps = json.GetProperty("steps").EnumerateArray().ToArray();
        Assert.True(steps.Length > 1);
        Assert.Equal("Staging changes", steps[^1].GetProperty("name").GetString());
        var staging = Assert.Single(steps[^1].GetProperty("messages").EnumerateArray());
        Assert.Equal("OK", staging.GetProperty("status").GetString());
        Assert.Contains("Staged the", staging.GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.True(File.Exists(app.PathOf("App/ui/form/layouts/Page.json")));
        using var repo = new Repository(app.Root);
        Assert.Equal(FileStatus.NewInIndex, repo.RetrieveStatus("App/ui/form/layouts/Page.json"));
    }

    [Fact]
    public async Task BackendV8RejectsV9WithoutChangingTheCheckout()
    {
        const string project = """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="Altinn.App.Api" Version="9.0.0" /></ItemGroup>
            </Project>
            """;
        using var app = new TestAppFolder(TestApp.Empty().WithFile(AppPaths.Project, project));

        CommitEverything(app);
        using var service = new AppUpgradeService(CompatibleSdk);
        var request = new AppUpgradeRequest(UpgradeKinds.BackendV8, app.Root, null, false, AllowDirty: false);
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
        using var repo = new Repository(app.Root);
        Assert.False(repo.RetrieveStatus().IsDirty);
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
        Assert.False(json.TryGetProperty("output", out _));
        Assert.Contains(expectedErrorSubstring, json.GetProperty("error").GetString() ?? "", StringComparison.Ordinal);
        Assert.Empty(json.GetProperty("steps").EnumerateArray());
        Assert.Equal(project, app.Text(AppPaths.Project));
        Assert.Equal(metadata, app.Text(AppPaths.Metadata));
    }
}
