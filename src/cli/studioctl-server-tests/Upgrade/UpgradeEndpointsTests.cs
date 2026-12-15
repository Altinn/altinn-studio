using System.Text.Json;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.StudioctlServer.Studioctl;
using Microsoft.AspNetCore.Http;
using Studioctl.Tests.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade;

public sealed class UpgradeEndpointsTests
{
    [Fact]
    public async Task BufferedResponseKeepsTheExistingShapeAndReportsEachDecisionOnce()
    {
        using var app = new TempAppFolder();
        app.WriteSourceApp();
        app.Write(
            "config/applicationmetadata.json",
            """
            {
              "dataTypes": [
                { "id": "form", "taskId": "Task_1" },
                { "id": "other", "taskId": "Task_2", "taskIds": ["Task_3"] }
              ]
            }
            """
        );
        using var service = new AppUpgradeService();
        var request = new AppUpgradeRequest("v9", app.Root, null, false, false);
        var response = await Endpoints.RunUpgrade(service, request, TestContext.Current.CancellationToken);

        Assert.Equal(StatusCodes.Status200OK, Assert.IsAssignableFrom<IStatusCodeHttpResult>(response).StatusCode);
        var value = Assert.IsAssignableFrom<IValueHttpResult>(response).Value;
        var result = JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web);
        Assert.Equal(3, result.GetProperty("exitCode").GetInt32());
        Assert.True(result.TryGetProperty("message", out _));
        Assert.True(result.TryGetProperty("output", out _));
        Assert.True(result.TryGetProperty("error", out _));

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
    public void FallbackMessagesMapEditedAndCleanStepsToOkAndSkip()
    {
        var edited = new UpgradeStep(
            "app.launchSettings",
            "Launch settings",
            new MigrationResult(edits: [WorkspaceEdit.Replace(AppPath.Parse("file"), [1], [2])])
        );
        Assert.False(edited.IsUnchanged);
        Assert.Equal("OK", Assert.Single(Endpoints.ToStepResponse(edited).Messages).Status);

        var clean = new UpgradeStep(
            "app.pdfServiceTasks",
            "PDF service tasks",
            new MigrationResult(),
            "No flags remain"
        );
        Assert.True(clean.IsUnchanged);
        Assert.Equal(
            new Endpoints.UpgradeMessageResponse("No flags remain", "SKIP"),
            Assert.Single(Endpoints.ToStepResponse(clean).Messages)
        );
    }
}
