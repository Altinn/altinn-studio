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

    [Theory]
    [InlineData("app.pdfServiceTasks", "No enablePdfCreation flags remain")]
    [InlineData("app.eFormidlingServiceTasks", "No legacy eFormidling configuration remains")]
    [InlineData("app.launchSettings", "Updated 1 file(s)")]
    public void SuccessfulEditsKeepTheSpecificConfirmationWhenThereIsOne(string ruleId, string expected)
    {
        var result = new MigrationResult(edits: [new DocumentEdit("file", [1], [2])]);
        var step = new UpgradeStep(ruleId, result);

        Assert.False(step.IsUnchanged);
        var message = Assert.Single(UpgradePresentation.Render(step).Messages);
        Assert.Equal(new UpgradeMessage(expected, UpgradeMessageStatus.Ok), message);
    }

    [Fact]
    public void SettingsAcrossFilesStayInFileOrderWithoutHidingAnIndependentFailure()
    {
        const string key = AppSettingsMigration.HostName;
        var later = UpgradeFinding.Manual($"v9.settings.{key}.remove") with
        {
            Subject = key,
            Detail = new SettingChanges([new SettingChange("z.json", null)]),
        };
        var earlier = UpgradeFinding.Changed($"v9.settings.{key}.removed") with
        {
            Subject = key,
            Detail = new SettingChanges([new SettingChange("a.json", null)]),
        };
        var failure = UpgradeFinding.Failed("migration.failed", new FileFailure("file missing", false));

        var settings = UpgradePresentation.RenderFindings([later, earlier]).ToArray();
        Assert.Equal([UpgradeMessageStatus.Warning, UpgradeMessageStatus.Todo], settings.Select(m => m.Status));
        Assert.Contains("a.json", settings[0].Text, StringComparison.Ordinal);
        Assert.Contains("z.json", settings[1].Text, StringComparison.Ordinal);

        var mixed = UpgradePresentation.RenderFindings([later, failure]).ToArray();
        Assert.Equal([UpgradeMessageStatus.Todo, UpgradeMessageStatus.Failed], mixed.Select(m => m.Status));
        Assert.Contains("file missing", mixed[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void SharedLayoutPassKeepsTheOriginalStepOrder()
    {
        var result = new AppUpgradeResult(
            true,
            0,
            "",
            "",
            "",
            [
                new UpgradeStep(
                    "layouts.documents",
                    MigrationResult.Grouped(
                        [new UpgradePart("layouts.pages", []), new UpgradePart("layouts.markers", [])],
                        []
                    )
                ),
                new UpgradeStep("app.requiredIndicatorTexts", new MigrationResult()),
            ]
        );

        Assert.Equal(
            ["Layout files", "Required field marker texts", "Required and optional field markers"],
            UpgradePresentation.Steps(result).Select(step => step.Name)
        );
    }

    [Fact]
    public void AFailedLookupKeepsTheDiagnosticWithoutASecondFailureMessage()
    {
        var report = new UpgradeReport();
        report.Record(
            "project.framework",
            new MigrationResult([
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
            ])
        );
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
        report.Record(
            "layouts.tasks",
            new MigrationResult([
                UpgradeFinding.Review("schema.noVersion"),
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
            ])
        );
        using var plan = new UpgradePlan(UpgradeOutcome.Manual, report, "", "");
        var run = new UpgradeRun("v9", null);
        run.Record(plan);

        var projected = Assert.Single(UpgradePresentation.Steps(run.Finish(plan.Outcome)));
        var manual = Assert.Single(projected.Messages, m => m.Status == UpgradeMessageStatus.Todo);
        Assert.Contains("form", manual.Text, StringComparison.Ordinal);
        Assert.Contains("Task_1", manual.Text, StringComparison.Ordinal);
        Assert.StartsWith("Kept schema references", projected.Messages[0].Text, StringComparison.Ordinal);
        Assert.Equal(UpgradeMessageStatus.Warning, projected.Messages[0].Status);
        Assert.Equal(2, Assert.Single(plan.Steps).Findings.Count);
    }
}
