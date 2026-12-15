using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class ProcessMigrationsTests
{
    private const string Namespaces =
        "xmlns:bpmn=\"http://www.omg.org/spec/BPMN/20100524/MODEL\" xmlns:altinn=\"http://altinn.no/process\" xmlns:old=\"http://altinn.no\"";

    private static string Process(params string[] tasks) =>
        $"<bpmn:definitions {Namespaces}>\n  <bpmn:process id=\"p\">\n"
        + string.Concat(tasks.Select(task => "    " + task + "\n"))
        + "  </bpmn:process>\n</bpmn:definitions>\n";

    private static string Typed(string id, string type, string element = "task") =>
        $"<bpmn:{element} id=\"{id}\"><bpmn:extensionElements><altinn:taskExtension><altinn:taskType>{type}</altinn:taskType></altinn:taskExtension></bpmn:extensionElements></bpmn:{element}>";

    private static Task<UpgradeRun> Run(string process, params IMigration[] migrations) =>
        UpgradeRun.Of(TestApp.Empty().WithFile(AppPaths.Process, process), migrations);

    [Fact]
    public async Task ATaskThatV7ReadAsADataTaskBecomesADataTask()
    {
        var run = await Run(
            Process(
                "<bpmn:task id=\"Task_1\" old:tasktype=\"data\">",
                "  <bpmn:incoming>Flow_1</bpmn:incoming>",
                "</bpmn:task>"
            ),
            new LegacyTaskTypes()
        );

        Assert.Equal(
            Process(
                "<bpmn:task id=\"Task_1\" old:tasktype=\"data\">",
                "  <bpmn:incoming>Flow_1</bpmn:incoming>",
                "  <bpmn:extensionElements>",
                "    <altinn:taskExtension>",
                "      <altinn:taskType>data</altinn:taskType>",
                "    </altinn:taskExtension>",
                "  </bpmn:extensionElements>",
                "</bpmn:task>"
            ),
            run.Text(AppPaths.Process)
        );
        var step = run.Step("app.legacyTaskTypes");
        Assert.Equal(StepStatus.Completed, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("process.legacyDataTaskType", FindingKind.Changed), (finding.Code, finding.Kind));
        Assert.Equal([new Evidence(AppPath.Parse(AppPaths.Process), 3, "Task_1")], finding.Evidence);
    }

    [Theory]
    [InlineData("<bpmn:task id=\"Task_1\" />")]
    [InlineData("<bpmn:task id=\"Task_1\" old:tasktype=\"confirmation\" />")]
    [InlineData("<bpmn:serviceTask id=\"Task_1\" old:tasktype=\"data\" />")]
    public async Task ATaskWithoutATypeThatNothingSaysTheTypeOfIsLeftToAPerson(string task)
    {
        var process = Process(Typed("typed", "data"), task);

        var run = await Run(process, new LegacyTaskTypes());

        Assert.Equal(process, run.Text(AppPaths.Process));
        var step = run.Step("app.legacyTaskTypes");
        Assert.Equal(StepStatus.Manual, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("process.untypedTask", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Contains("'Task_1'", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATaskWhoseTypeTheAppCarriesOutItselfIsWrittenAsAServiceTask()
    {
        var run = await Run(
            Process(
                Typed("form", "data"),
                Typed("pdf", "pdf"),
                Typed("custom", "ours"),
                Typed("sent", "eFormidling", "serviceTask")
            ),
            new ServiceTaskElements()
        );

        Assert.Equal(
            Process(
                Typed("form", "data"),
                Typed("pdf", "pdf", "serviceTask"),
                Typed("custom", "ours"),
                Typed("sent", "eFormidling", "serviceTask")
            ),
            run.Text(AppPaths.Process)
        );
        var finding = Assert.Single(run.Step("app.serviceTaskElements").Findings);
        Assert.Equal(("process.serviceTaskElement", FindingKind.Changed), (finding.Code, finding.Kind));
        Assert.Contains("'pdf'", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheProcessMigrationsHaveNothingToSayAboutAProcessV9Reads()
    {
        var process = Process(Typed("form", "data"), Typed("pdf", "pdf", "serviceTask"));

        var run = await Run(process, new ProcessTasks(), new LegacyTaskTypes(), new ServiceTaskElements());

        Assert.Equal(process, run.Text(AppPaths.Process));
        Assert.All(run.Steps, step => Assert.Empty(step.Findings));
        Assert.All(
            (await UpgradeRun.Of(TestApp.Empty(), new LegacyTaskTypes(), new ServiceTaskElements())).Steps,
            step => Assert.Empty(step.Findings)
        );
    }

    [Fact]
    public async Task ATaskThatCannotBeReadIsReportedByTheCheckAndLeftAsItIsByTheMigrations()
    {
        var process = Process("<bpmn:task old:tasktype=\"data\" />", Typed("pdf", "pdf"));

        var run = await Run(process, new ProcessTasks(), new LegacyTaskTypes(), new ServiceTaskElements());

        Assert.Equal(
            Process("<bpmn:task old:tasktype=\"data\" />", Typed("pdf", "pdf", "serviceTask")),
            run.Text(AppPaths.Process)
        );
        var check = run.Step("app.processTasks");
        Assert.Equal(StepStatus.Manual, check.Status);
        Assert.Equal("/definitions/process/task[1]/@id", Assert.Single(check.Findings).Evidence[0].Symbol);
        Assert.Empty(run.Step("app.legacyTaskTypes").Findings);
    }

    [Theory]
    [InlineData("<not-closed>", "file.unreadable")]
    [InlineData("<root />", "file.unreadablePart")]
    public async Task AProcessFileThatCannotBeReadBlocksTheMigrations(string process, string code)
    {
        var run = await Run(process, new ProcessTasks(), new LegacyTaskTypes(), new ServiceTaskElements());

        Assert.Equal(code, Assert.Single(run.Step("app.read").Findings).Code);
        Assert.All(
            run.Steps.Where(step => step.Id != "app.read"),
            step => Assert.Equal(StepStatus.Blocked, step.Status)
        );
    }

    [Fact]
    public async Task ASequenceFlowOrGatewayThatCannotBeReadIsReportedByTheProcessCheck()
    {
        var run = await Run(
            Process(
                Typed("Task_Send", "eFormidling", "serviceTask"),
                Typed("Task_Wait", "feedback"),
                "<bpmn:sequenceFlow id=\"f\" targetRef=\"Task_Wait\" />",
                "<bpmn:exclusiveGateway />"
            ),
            new ProcessTasks()
        );

        var step = run.Step("app.processTasks");
        Assert.Equal(
            ["/definitions/process/sequenceFlow[1]/@sourceRef", "/definitions/process/exclusiveGateway[1]/@id"],
            step.Findings.Select(finding => finding.Evidence[0].Symbol)
        );
    }
}
