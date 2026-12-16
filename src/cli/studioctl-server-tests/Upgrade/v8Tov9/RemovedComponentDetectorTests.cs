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
        _app.Write("ui/Task_1/layouts/Roles.json", roles);
        _app.Write("ui/Task_2/layouts/People.json", people);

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
            "`SimpleTable`: Roles.json ('roles', 'documents'), People.json ('people').",
            findings[0].Message,
            StringComparison.Ordinal
        );
        Assert.Equal(
            [
                UpgradeEvidence.File("App/ui/Task_1/layouts/Roles.json", symbol: "SimpleTable"),
                UpgradeEvidence.File("App/ui/Task_2/layouts/People.json", symbol: "SimpleTable"),
            ],
            findings[0].Evidence
        );
        Assert.Contains("`AddToList`: People.json ('add-person').", findings[1].Message, StringComparison.Ordinal);
        Assert.Equal(roles, _app.Read("ui/Task_1/layouts/Roles.json"));
        Assert.Equal(people, _app.Read("ui/Task_2/layouts/People.json"));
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
