using System.Text.Json;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.StudioctlServer.Studioctl;
using Microsoft.AspNetCore.Http;
using NuGet.Versioning;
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
}
