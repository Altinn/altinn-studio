using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.ProcessAdvisories;
using Altinn.Studio.Cli.Upgrade.v8Tov9.ProcessRewiring;
using static Studioctl.Tests.Upgrade.v8Tov9.BpmnBuilder;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class FiksArkivFeedbackTaskMigrationTests : IDisposable
{
    private const string ProcessPath = "config/process/process.bpmn";
    private const string Reject = """["equals",["gatewayAction"],"reject"]""";
    private const string NotReject = """["notEquals",["gatewayAction"],"reject"]""";

    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private Task<MigrationResult> Migrate() => FiksArkivFeedbackTaskMigration.Migrate(_app.Root);

    /// <summary>The shape of Altinn Studio's Fiks Arkiv template, with a second gateway after the feedback task.</summary>
    private static string TemplateProcess(string secondRejectTarget = "Task_Error", string fiksType = "fiksArkiv") =>
        Process(
            StartEvent("Start"),
            Task("Task_Form", "data"),
            ServiceTask("Task_Fiks", fiksType),
            Gateway("Gateway_Sent"),
            Task("Task_Wait", "feedback"),
            Gateway("Gateway_Receipt"),
            Task("Task_Error", "data"),
            Task("Task_Error_2", "data"),
            EndEvent("End"),
            Flow("f1", "Start", "Task_Form"),
            Flow("f2", "Task_Form", "Task_Fiks"),
            Flow("f3", "Task_Fiks", "Gateway_Sent"),
            ConditionalFlow("f4", "Gateway_Sent", "Task_Wait", NotReject),
            ConditionalFlow("f5", "Gateway_Sent", "Task_Error", Reject),
            Flow("f6", "Task_Wait", "Gateway_Receipt"),
            ConditionalFlow("f7", "Gateway_Receipt", "End", NotReject),
            ConditionalFlow("f8", "Gateway_Receipt", secondRejectTarget, Reject),
            Flow("f9", "Task_Error", "Task_Form"),
            Flow("f10", "Task_Error_2", "Task_Form")
        );

    [Fact]
    public async Task RemovesTheFeedbackTaskAndTheGatewayAfterIt()
    {
        _app.Write(ProcessPath, TemplateProcess());

        var result = await Migrate();

        Assert.Equal(
            Process(
                StartEvent("Start"),
                Task("Task_Form", "data"),
                ServiceTask("Task_Fiks", "fiksArkiv"),
                Gateway("Gateway_Sent"),
                Task("Task_Error", "data"),
                Task("Task_Error_2", "data"),
                EndEvent("End"),
                Flow("f1", "Start", "Task_Form"),
                Flow("f2", "Task_Form", "Task_Fiks"),
                Flow("f3", "Task_Fiks", "Gateway_Sent"),
                ConditionalFlow("f4", "Gateway_Sent", "End", NotReject),
                ConditionalFlow("f5", "Gateway_Sent", "Task_Error", Reject),
                Flow("f9", "Task_Error", "Task_Form"),
                Flow("f10", "Task_Error_2", "Task_Form")
            ),
            _app.Read(ProcessPath)
        );
        Assert.Equal(
            [
                "Removed the feedback task 'Task_Wait', and the gateway 'Gateway_Receipt' after it, after the Fiks "
                    + "Arkiv service task 'Task_Fiks' in config/process/process.bpmn; 'Gateway_Sent' now leads "
                    + "straight to 'End'. In v8 the feedback task held the instance until the receipt arrived. In v9 "
                    + "the Fiks Arkiv task waits for the receipt itself and ends with its error action when the "
                    + "archiving fails, and nothing would move an instance on from the feedback task. Deploy the "
                    + "first v9 version at a quiet time, when no instance is waiting in the feedback task: v9 cannot "
                    + "move those on. To see which are waiting, search the app's instances in Storage with "
                    + "process.currentTask=Task_Wait.",
            ],
            result.Warnings
        );
        Assert.Empty(new FeedbackAfterServiceTaskAdvisor(_app.Root).Analyze().Messages);
    }

    [Fact]
    public async Task RemovesAFeedbackTaskRightAfterTheFiksArkivTask()
    {
        _app.Write(
            ProcessPath,
            Process(
                ServiceTask("Task_Fiks", "fiksArkiv"),
                Task("Task_Wait", "feedback"),
                EndEvent("End"),
                Flow("f1", "Task_Fiks", "Task_Wait"),
                Flow("f2", "Task_Wait", "End")
            )
        );

        var result = await Migrate();

        Assert.Equal(
            Process(ServiceTask("Task_Fiks", "fiksArkiv"), EndEvent("End"), Flow("f1", "Task_Fiks", "End")),
            _app.Read(ProcessPath)
        );
        Assert.StartsWith(
            "Removed the feedback task 'Task_Wait' after the Fiks Arkiv service task 'Task_Fiks' in "
                + "config/process/process.bpmn; 'Task_Fiks' now leads straight to 'End'.",
            Assert.Single(result.Warnings),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task LeavesItWhenTheGatewayAfterItRejectsSomewhereElse()
    {
        var process = TemplateProcess(secondRejectTarget: "Task_Error_2");
        _app.Write(ProcessPath, process);

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Empty(result.Messages);
    }

    [Fact]
    public async Task LeavesAFeedbackTaskAfterAnotherServiceTask()
    {
        var process = TemplateProcess(fiksType: "eFormidling");
        _app.Write(ProcessPath, process);

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Empty(result.Messages);
    }

    [Theory]
    [InlineData("ui/Task_Wait/Settings.json", "{}")]
    [InlineData("config/applicationmetadata.json", """{ "dataTypes": [{ "id": "receipt", "taskId": "Task_Wait" }] }""")]
    [InlineData("appsettings.json", """{ "FiksArkivSettings": { "Receipt": { "TaskId": "Task_Wait" } } }""")]
    [InlineData("logic/Receipt.cs", """class Receipt { const string Task = "Task_Wait"; }""")]
    public async Task LeavesAFeedbackTaskThatSomethingElseNames(string file, string content)
    {
        var process = TemplateProcess();
        _app.Write(ProcessPath, process);
        _app.Write(file, content);

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Empty(result.Messages);
    }

    [Fact]
    public async Task ADataFileInBinDoesNotCount()
    {
        _app.Write(ProcessPath, TemplateProcess());
        _app.Write("bin/Debug/config/applicationmetadata.json", """{ "taskId": "Task_Wait" }""");

        var result = await Migrate();

        Assert.Single(result.Warnings);
    }
}
