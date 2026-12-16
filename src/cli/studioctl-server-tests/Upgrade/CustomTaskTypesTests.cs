using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using static Studioctl.Tests.Upgrade.Bpmn;

namespace Studioctl.Tests.Upgrade;

public sealed class CustomTaskTypesTests
{
    [Fact]
    public async Task ACustomTaskTypeIsNamedWithItsTasksInOneWarning()
    {
        var step = await Run(
            Process(
                Task("Task_1", "data"),
                Task("Task_2", "approval"),
                ServiceTask("Task_3", "archiving"),
                Task("Task_4", "approval")
            ),
            new CustomTaskTypes()
        );

        Assert.Equal(StepStatus.Completed, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("process.customTaskTypes", FindingKind.Warning), (finding.Code, finding.Kind));
        Assert.Contains("'approval' (Task_2, Task_4), 'archiving' (Task_3)", finding.Message, StringComparison.Ordinal);
        Assert.Equal(["Task_2", "Task_3", "Task_4"], finding.Evidence.Select(where => where.Symbol));
    }

    [Theory]
    [InlineData("data")]
    [InlineData("confirmation")]
    [InlineData("feedback")]
    [InlineData("signing")]
    [InlineData("payment")]
    [InlineData("NullType")]
    public async Task ATaskTypeOfTheAppLibraryIsNotCustom(string type)
    {
        Assert.Empty((await Run(Process(Task("Task_1", type)), new CustomTaskTypes())).Findings);
    }

    [Theory]
    [InlineData("pdf")]
    [InlineData("subformPdf")]
    [InlineData("eFormidling")]
    [InlineData("fiksArkiv")]
    public async Task AServiceTaskTypeOfTheAppLibraryIsNotCustom(string type)
    {
        Assert.Empty((await Run(Process(ServiceTask("Task_1", type)), new CustomTaskTypes())).Findings);
    }

    [Theory]
    [InlineData("Data")]
    [InlineData(" data ")]
    public async Task ADeviatingSpellingIsCustom(string type)
    {
        var step = await Run(Process(Task("Task_1", type)), new CustomTaskTypes());

        Assert.Contains($"'{type}' (Task_1)", Assert.Single(step.Findings).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEmptyTaskTypeIsSkippedByCustomTaskTypes()
    {
        Assert.Empty(
            (await Run(Process(Task("Task_1", ""), ServiceTask("Task_2", "")), new CustomTaskTypes())).Findings
        );
    }

    [Fact]
    public async Task AProcessWithoutTasksAndAnAppWithoutAProcessAreSilent()
    {
        var noTasks = await Run(
            Process(
                "<bpmn:startEvent id=\"Start\" />",
                "<bpmn:exclusiveGateway id=\"Gateway_1\" />",
                "<bpmn:endEvent id=\"End\" />"
            ),
            new CustomTaskTypes()
        );
        Assert.Empty(noTasks.Findings);

        var noFile = await UpgradeRun.Of(TestApp.Empty(), new CustomTaskTypes());
        Assert.Empty(noFile.Step("app.customTaskTypes").Findings);
    }

    [Fact]
    public async Task AnUnreadableProcessBlocksTheCheck()
    {
        var run = await UpgradeRun.Of(
            TestApp.Empty().WithFile(AppPaths.Process, "<bpmn:definitions"),
            new CustomTaskTypes()
        );

        Assert.Equal("file.unreadable", Assert.Single(run.Step("app.read").Findings).Code);
        Assert.Equal(StepStatus.Blocked, run.Step("app.customTaskTypes").Status);
    }
}
