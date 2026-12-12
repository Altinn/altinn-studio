using System.Text.Json;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.StudioctlServer.Studioctl;
using Microsoft.AspNetCore.Http;
using Studioctl.Tests.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade;

public sealed class UpgradePresentationTests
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
        app.Write(
            "appsettings.json",
            """
            {
              "GeneralSettings": {
                "HostName": "old.example.org"
              }
            }
            """
        );
        using var service = new AppUpgradeService();
        var request = new AppUpgradeRequest("v9", app.Root, null, false, false);
        var response = await Endpoints.RunUpgrade(service, request, TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status200OK, Assert.IsAssignableFrom<IStatusCodeHttpResult>(response).StatusCode);
        var value = Assert.IsAssignableFrom<IValueHttpResult>(response).Value;
        var result = JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web);
        Assert.Equal(["message", "exitCode", "output", "error", "steps"], result.EnumerateObject().Select(p => p.Name));
        Assert.Equal("upgrade completed", result.GetProperty("message").GetString());
        Assert.Equal(3, result.GetProperty("exitCode").GetInt32());
        var steps = result.GetProperty("steps").EnumerateArray().ToArray();
        foreach (var step in steps)
        {
            Assert.Equal(["name", "messages"], step.EnumerateObject().Select(p => p.Name));
            foreach (var message in step.GetProperty("messages").EnumerateArray())
                Assert.Equal(["text", "status"], message.EnumerateObject().Select(p => p.Name));
        }

        JsonElement.ArrayEnumerator Messages(string name) =>
            Assert
                .Single(steps, step => step.GetProperty("name").GetString() == name)
                .GetProperty("messages")
                .EnumerateArray();

        var bindings = Messages("Data type taskIds").ToArray();
        Assert.Equal(2, bindings.Length);
        var changed = Assert.Single(bindings, m => m.GetProperty("status").GetString() == "OK");
        Assert.Equal(
            "Replaced taskId with taskIds on data type(s) 'form' in config/applicationmetadata.json; v9 reads only taskIds.",
            changed.GetProperty("text").GetString()
        );
        var manual = Assert.Single(bindings, m => m.GetProperty("status").GetString() == "TODO");
        Assert.Contains("'other' (taskId 'Task_2')", manual.GetProperty("text").GetString(), StringComparison.Ordinal);

        var host = Assert.Single(Messages("GeneralSettings host name"));
        Assert.Equal("WARN", host.GetProperty("status").GetString());
        Assert.Equal(
            "Removed GeneralSettings:HostName from appsettings.json: the platform and studioctl set it.",
            host.GetProperty("text").GetString()
        );
        Assert.Equal(
            "SKIP",
            Assert.Single(Messages("JsonObjectInDataResponse feature flag")).GetProperty("status").GetString()
        );
        Assert.Equal("SKIP", Assert.Single(Messages("Staging changes")).GetProperty("status").GetString());
        Assert.DoesNotContain(
            steps,
            step =>
                step.GetProperty("name").GetString() is "App settings" or "C# source files" or "Generated type names"
        );
    }

    [Fact]
    public void SharedLayoutPassKeepsTheOriginalStepOrder()
    {
        var pages = new UpgradeStep("Layout files", []);
        var markers = new UpgradeStep("Required and optional field markers", []);
        var texts = new UpgradeStep("Required field marker texts", [], RuleId: "app.requiredIndicatorTexts");
        var layouts = new UpgradeStep("Layouts", [], RuleId: "layouts.documents") { Parts = [pages, markers] };
        var result = new AppUpgradeResult(true, 0, "", "", "", [layouts, texts]);

        Assert.Equal([pages, texts, markers], UpgradePresentation.Steps(result));
    }

    [Fact]
    public void AFailedLookupKeepsTheDiagnosticWithoutASecondFailureMessage()
    {
        var report = new UpgradeReport();
        var step = report.BeginStep("Project file", "project.framework");
        step.Describe([
            UpgradeFinding.Decision(
                "project.packageSearchFailed",
                "project",
                "checkPackageSources",
                UpgradeSeverity.Error,
                UpgradeDisposition.Failed,
                [
                    new UpgradeEvidence("App/App.csproj", 0, "")
                    {
                        PackageTarget = new(9, "9.0.0-preview.10", "Altinn.App.Api", 1),
                    },
                ]
            ) with
            {
                Detail = new PackageSearchDiagnostic("package lookup failed"),
            },
        ]);
        using var plan = new UpgradePlan(UpgradeOutcome.Failed, report, "", "");
        var run = new UpgradeRun("v9", null);
        run.Record(plan);
        var result = run.Finish(plan.Outcome);

        var projected = Assert.Single(UpgradePresentation.Steps(result));
        Assert.Equal(
            new UpgradeMessage(
                "dotnet package search failed for Altinn.App.Api with exit code 1: package lookup failed",
                UpgradeMessageStatus.Failed
            ),
            Assert.Single(projected.Messages)
        );
        Assert.Single(plan.Findings, finding => finding.Code == "project.packageSearchFailed");
    }

    [Fact]
    public void ManualWorkSurvivesWhenAReportedStepAlsoHasAnIndependentWarning()
    {
        var report = new UpgradeReport();
        var step = report.BeginStep("Task-folder UI settings", "layouts.tasks");
        step.Add("earlier warning", UpgradeMessageStatus.Warning);
        step.Describe([
            UpgradeFinding.Decision(
                "task.defaultDataType.missing",
                "Task settings",
                "connectDataModel",
                UpgradeSeverity.Manual,
                UpgradeDisposition.Manual,
                [
                    new UpgradeEvidence("App/ui/layout-sets.json", 0, "form")
                    {
                        Layout = new LayoutSetLocation("form", null, null),
                    },
                ]
            ) with
            {
                Subject = "Task_1",
            },
        ]);
        using var plan = new UpgradePlan(UpgradeOutcome.Manual, report, "", "");
        var run = new UpgradeRun("v9", null);
        run.Record(plan);

        var projected = Assert.Single(UpgradePresentation.Steps(run.Finish(plan.Outcome)));
        var manual = Assert.Single(projected.Messages, m => m.Status == UpgradeMessageStatus.Todo);
        Assert.Contains("form", manual.Text, StringComparison.Ordinal);
        Assert.Contains("Task_1", manual.Text, StringComparison.Ordinal);
        Assert.Contains(new UpgradeMessage("earlier warning", UpgradeMessageStatus.Warning), projected.Messages);
        Assert.Single(Assert.Single(plan.Steps).Messages);
    }
}
