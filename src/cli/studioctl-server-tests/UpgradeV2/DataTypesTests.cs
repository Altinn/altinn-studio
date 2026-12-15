using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class DataTypesTests
{
    private static async Task<UpgradeStep> Check(string metadata) =>
        (await UpgradeRun.Of(TestApp.Empty().WithFile(AppPaths.Metadata, metadata), new DataTypes())).Step(
            "app.dataTypes"
        );

    [Fact]
    public async Task HasNothingToSayAboutDataTypesThatBothVersionsRead()
    {
        var step = await Check("""{"dataTypes":[{"id":"a","taskId":"Task_1"},{"id":"b","taskIds":["Task_1"]}]}""");

        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Empty(step.Findings);
    }

    [Fact]
    public async Task ADataTypeThatAVersionCannotReadIsLeftToAPersonOncePerProblem()
    {
        var step = await Check(
            """
            {"dataTypes":[
              {"taskId":"Task_1"},
              {"id":"a","taskId":7},
              {"id":"b","taskIds":"Task_1"},
              {"id":"c","allowedContributers":"app:owned"}
            ]}
            """
        );

        Assert.Equal(StepStatus.Manual, step.Status);
        Assert.All(
            step.Findings,
            finding => Assert.Equal(("file.unreadablePart", FindingKind.Manual), (finding.Code, finding.Kind))
        );
        Assert.Equal(
            ["/dataTypes/0/id", "/dataTypes/1/taskId", "/dataTypes/2/taskIds", "/dataTypes/3/allowedContributers"],
            step.Findings.Select(finding => finding.Evidence[0].Symbol)
        );
        Assert.Equal([2, 3, 4, 5], step.Findings.Select(finding => finding.Evidence[0].Line));
    }

    [Fact]
    public async Task DataTypesThatShareAnIdAreWorthALook()
    {
        var step = await Check("""{"dataTypes":[{"id":"a"},{"id":"b"},{"id":"a"}]}""");

        Assert.Equal(StepStatus.Completed, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("metadata.repeatedId", FindingKind.Warning), (finding.Code, finding.Kind));
        Assert.Contains("'a'", finding.Message, StringComparison.Ordinal);
        Assert.Equal(2, finding.Evidence.Count);
    }

    [Fact]
    public async Task ItReadsTheAppAsItWasBeforeTheUpgrade()
    {
        var app = TestApp.Empty().WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"a","taskId":"Task_1"}]}""");

        var run = await UpgradeRun.Of(app, new DataTypeTaskIds(), new DataTypes());

        Assert.Empty(MigrationGraph.Build([new DataTypeTaskIds(), new DataTypes()]).WaitsFor(1));
        Assert.Empty(run.Step("app.dataTypes").Findings);
    }
}
