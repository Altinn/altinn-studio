using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using static Studioctl.Tests.Upgrade.TestPage;

namespace Studioctl.Tests.Upgrade;

public sealed class RemovedComponentsTests
{
    private const string Id = "layouts.removedComponents";

    [Fact]
    public async Task SaysWhereEachRemovedComponentIsAndWhatToUse()
    {
        const string first = "App/ui/Task_1/layouts/Form.json";
        const string second = "App/ui/Task_2/layouts/Form.json";
        const string roles = """
            { "data": { "layout": [
              { "id": "roles", "type": "SimpleTable", "title": "Roles", "columns": [] },
              { "id": "name", "type": "Input" },
              { "id": "documents", "type": "SimpleTable", "title": "Documents", "columns": [] }
            ] } }
            """;
        const string people = """
            { "data": { "layout": [
              { "id": "add-person", "type": "AddToList", "title": "Add" },
              { "id": "people", "type": "SimpleTable", "title": "People", "columns": [] }
            ] } }
            """;

        var run = await UpgradeRun.Of(
            TestApp.Empty().WithFile(first, roles).WithFile(second, people),
            new RemovedComponents()
        );

        var step = run.Step(Id);
        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.Equal(
            [
                $"v9 no longer has the component `SimpleTable`: {first} ('roles', 'documents'), {second} ('people'). "
                    + "Use `RepeatingGroup` for rows in the data model. For rows from another source, such as an external "
                    + "API, use `List` with `secure` set to `true` and an `IInstanceDataListProvider` in the app code.",
                $"v9 no longer has the component `AddToList`: {second} ('add-person'). "
                    + "Use `RepeatingGroup`, which lets users add rows.",
            ],
            step.Findings.Select(finding => finding.Message)
        );
        Assert.Equal(
            [
                new Evidence(AppPath.Parse(first), 2, "roles"),
                new Evidence(AppPath.Parse(first), 4, "documents"),
                new Evidence(AppPath.Parse(second), 3, "people"),
            ],
            step.Findings[0].Evidence
        );
        Assert.Equal(roles, run.Text(first));
        Assert.Equal(people, run.Text(second));
    }

    [Fact]
    public async Task NamesTheTaskFoldersTheUpgradeMovesThePageTo()
    {
        var app = WithPage(
                """{"data":{"layout":[{"id":"people","type":"SimpleTable","title":"People","columns":[]}]}}"""
            )
            .WithFile(
                AppPaths.LayoutSets,
                """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1","Task_2"]}]}"""
            )
            .WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"model"}]}""")
            .WithFile(
                AppPaths.Process,
                """
                <bpmn:definitions xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:altinn="http://altinn.no/process">
                  <bpmn:process id="p">
                    <bpmn:task id="Task_1"><bpmn:extensionElements><altinn:taskExtension><altinn:taskType>data</altinn:taskType></altinn:taskExtension></bpmn:extensionElements></bpmn:task>
                    <bpmn:task id="Task_2"><bpmn:extensionElements><altinn:taskExtension><altinn:taskType>data</altinn:taskType></altinn:taskExtension></bpmn:extensionElements></bpmn:task>
                  </bpmn:process>
                </bpmn:definitions>
                """
            );

        var run = await UpgradeRun.Of(V8App.Upgradable(app), [.. new V8ToV9Upgrade().Migrations()]);

        Assert.Equal(StepStatus.Completed, run.Step("layouts.tasks").Status);
        Assert.Contains(
            "App/ui/Task_1/layouts/Start.json ('people'), App/ui/Task_2/layouts/Start.json ('people').",
            Assert.Single(run.Step(Id).Findings).Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task SaysNothingOfComponentsV9Has()
    {
        var run = await UpgradeRun.Of(
            WithComponents("""{"id":"people","type":"List","dataListId":"people"}"""),
            new RemovedComponents()
        );

        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Empty(run.Step(Id).Findings);
    }
}
