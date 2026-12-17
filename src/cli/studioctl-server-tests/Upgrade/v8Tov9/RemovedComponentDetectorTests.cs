using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class RemovedComponentDetectorTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task ReportsEachRemovedComponentTypeOnceAndLeavesTheLayoutsUnchanged()
    {
        const string roles = """
            { "data": { "layout": [
              { "id": "roles", "type": "SimpleTable", "title": "Roles", "columns": [] },
              { "id": "name", "type": "Input" },
              { "id": "documents", "type": "SimpleTable", "title": "Documents", "columns": [] }
            ] } }
            """;
        const string people = """
            { "data": { "layout": [
              { "id": "add-person", "type": "AddToList", "title": "Person" },
              { "id": "people", "type": "SimpleTable", "title": "People", "columns": [] }
            ] } }
            """;
        _app.Write("ui/Task_1/layouts/Form.json", roles);
        _app.Write("ui/Task_2/layouts/Form.json", people);

        var findings = await _app.ApplyLayouts(RemovedComponentDetector.Detect);

        Assert.Equal(2, findings.Count);
        Assert.All(
            findings,
            finding =>
            {
                Assert.Equal("layouts.removedComponent", finding.Code);
                Assert.Equal(UpgradeFindingKind.Manual, finding.Kind);
            }
        );
        Assert.Contains(
            "`SimpleTable`: Task_1/layouts/Form.json ('roles', 'documents'), Task_2/layouts/Form.json ('people').",
            findings[0].Message,
            StringComparison.Ordinal
        );
        Assert.Equal(
            [
                UpgradeEvidence.File("App/ui/Task_1/layouts/Form.json", symbol: "SimpleTable"),
                UpgradeEvidence.File("App/ui/Task_2/layouts/Form.json", symbol: "SimpleTable"),
            ],
            findings[0].Evidence
        );
        Assert.Contains(
            "`AddToList`: Task_2/layouts/Form.json ('add-person').",
            findings[1].Message,
            StringComparison.Ordinal
        );
        Assert.Equal(roles, _app.Read("ui/Task_1/layouts/Form.json"));
        Assert.Equal(people, _app.Read("ui/Task_2/layouts/Form.json"));
    }

    [Fact]
    public async Task ReportsTheTaskFoldersALayoutSetEndsUpIn()
    {
        _app.Write(
            "ui/layout-sets.json",
            """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1","Task_2"]}]}"""
        );
        _app.Write("ui/form/Settings.json", """{"pages":{"order":["Form"]}}""");
        _app.Write(
            "ui/form/layouts/Form.json",
            """{ "data": { "layout": [{ "id": "people", "type": "SimpleTable", "title": "People", "columns": [] }] } }"""
        );
        _app.Write("config/applicationmetadata.json", """{"dataTypes":[{"id":"model"}]}""");
        _app.Write(
            "config/process/process.bpmn",
            BpmnBuilder.Process(BpmnBuilder.Task("Task_1", "data"), BpmnBuilder.Task("Task_2", "data"))
        );
        var report = new UpgradeReport();

        await _app.Pipeline(report, TestContext.Current.CancellationToken).Run(new LayoutMigrations(_app.Root).Rules());

        Assert.False(Directory.Exists(Path.Combine(_app.Root, "App", "ui", "form")));
        var finding = Assert.Single(report.Findings, f => f.Code == "layouts.removedComponent");
        Assert.Contains(
            "`SimpleTable`: Task_1/layouts/Form.json ('people'), Task_2/layouts/Form.json ('people').",
            finding.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task ReportsNothingForComponentsV9Has()
    {
        _app.Write(
            "ui/Task_1/layouts/Form.json",
            """{ "data": { "layout": [{ "id": "people", "type": "RepeatingGroup", "children": [] }] } }"""
        );

        Assert.Empty(await _app.ApplyLayouts(RemovedComponentDetector.Detect));
    }
}
