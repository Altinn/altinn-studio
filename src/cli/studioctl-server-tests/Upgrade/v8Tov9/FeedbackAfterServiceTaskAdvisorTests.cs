using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.ProcessAdvisories;
using static Studioctl.Tests.Upgrade.v8Tov9.BpmnBuilder;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class FeedbackAfterServiceTaskAdvisorTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private MigrationResult Analyze(string? bpmn)
    {
        if (bpmn is not null)
            _app.Write("config/process/process.bpmn", bpmn);

        return new FeedbackAfterServiceTaskAdvisor(_app.Root).Analyze();
    }

    [Fact]
    public void FeedbackDirectlyBehindServiceTask_Warns()
    {
        var result = Analyze(
            Process(
                Task("Task_1", "data"),
                ServiceTask("Task_Send", "eFormidling"),
                Task("Task_Wait", "feedback"),
                Flow("f1", "Task_1", "Task_Send"),
                Flow("f2", "Task_Send", "Task_Wait")
            )
        );

        var decision = Assert.Single(result.Findings);
        Assert.Equal("process.removeReceiptWait", decision.Code);
        Assert.Equal(UpgradeFindingKind.Manual, decision.Kind);
        Assert.Equal(["Task_Wait", "Task_Send"], decision.Evidence.Select(site => site.Symbol));
        Assert.True(decision.RequiresManualWork);

        var todo = Assert.Single(result.Todos);
        Assert.Contains("'Task_Wait'", todo, StringComparison.Ordinal);
        Assert.Contains("eFormidling", todo, StringComparison.Ordinal);
        Assert.Contains("'Task_Send'", todo, StringComparison.Ordinal);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void FeedbackBehindServiceTaskThroughGateway_Warns()
    {
        var result = Analyze(
            Process(
                ServiceTask("Task_Send", "eFormidling"),
                Gateway("Gateway_1"),
                Task("Task_Wait", "feedback"),
                Flow("f1", "Task_Send", "Gateway_1"),
                Flow("f2", "Gateway_1", "Task_Wait")
            )
        );

        Assert.Single(result.Todos);
    }

    [Fact]
    public void FeedbackBehindDataTask_GetsOnlyTheDeployWindowWarning()
    {
        // data -> feedback is the ordinary pattern (waiting for an org-driven decision) and stays
        // valid in v9, so there is nothing to change - but an instance waiting there for a receipt
        // at the first v9 deploy won't move on.
        var result = Analyze(
            Process(Task("Task_1", "data"), Task("Task_Wait", "feedback"), Flow("f1", "Task_1", "Task_Wait"))
        );

        Assert.Empty(result.Todos);
        var warning = Assert.Single(result.Warnings);
        Assert.Contains("process.currentTask=Task_Wait", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void NoFeedbackTask_StaysSilent()
    {
        var result = Analyze(
            Process(Task("Task_1", "data"), ServiceTask("Task_Send", "eFormidling"), Flow("f1", "Task_1", "Task_Send"))
        );

        Assert.Empty(result.Messages);
    }

    [Fact]
    public void GatewayStopsAtNonServiceOrigins()
    {
        // The gateway's other branch comes from a data task; only the service-task origin warns,
        // and it warns once.
        var result = Analyze(
            Process(
                Task("Task_1", "data"),
                ServiceTask("Task_Send", "eFormidling"),
                Gateway("Gateway_1"),
                Task("Task_Wait", "feedback"),
                Flow("f1", "Task_1", "Gateway_1"),
                Flow("f2", "Task_Send", "Gateway_1"),
                Flow("f3", "Gateway_1", "Task_Wait")
            )
        );

        Assert.Single(result.Todos);
    }

    [Fact]
    public void GatewayCycle_Terminates()
    {
        var result = Analyze(
            Process(
                Gateway("Gateway_1"),
                Gateway("Gateway_2"),
                Task("Task_Wait", "feedback"),
                Flow("f1", "Gateway_1", "Gateway_2"),
                Flow("f2", "Gateway_2", "Gateway_1"),
                Flow("f3", "Gateway_2", "Task_Wait")
            )
        );

        Assert.Empty(result.Todos);
        Assert.Single(result.Warnings);
    }

    [Fact]
    public void NoProcessBpmn_NoWarningsNoManualAction()
    {
        var result = Analyze(bpmn: null);

        Assert.Empty(result.Warnings);
        Assert.Empty(result.Todos);
    }

    [Theory]
    [InlineData("eFormidling", "eFormidling")]
    [InlineData("fiksArkiv", "Fiks Arkiv")]
    public void ReceiptPredecessor_SaysToRemoveTheFeedbackTask(string taskType, string serviceName)
    {
        // Not a "may be redundant" case: the v9 eFormidling and Fiks Arkiv service tasks wait for the
        // receipt themselves, and v8's handling that moved the instance out of the feedback task when
        // the receipt arrived is gone - so a trailing feedback task strands the instance.
        var result = Analyze(
            Process(
                ServiceTask("Task_Send", taskType),
                Task("Task_Wait", "feedback"),
                Flow("f1", "Task_Send", "Task_Wait")
            )
        );

        Assert.Empty(result.Warnings);
        var todo = Assert.Single(result.Todos);
        Assert.StartsWith(
            $"Remove the feedback task 'Task_Wait' after the {serviceName} service task 'Task_Send'.",
            todo,
            StringComparison.Ordinal
        );
        Assert.Contains("process.currentTask=Task_Wait", todo, StringComparison.Ordinal);
    }

    [Fact]
    public void OtherServiceTaskPredecessor_WarnsThatReviewIsNeeded()
    {
        using var app = new TempAppFolder();
        app.Write(
            "config/process/process.bpmn",
            Process(
                ServiceTask("Task_Custom", "archiveCopy"),
                Task("Task_Wait", "feedback"),
                Flow("f1", "Task_Custom", "Task_Wait")
            )
        );

        var result = new FeedbackAfterServiceTaskAdvisor(app.Root).Analyze();

        Assert.Empty(result.Warnings);
        var todo = Assert.Single(result.Todos);
        Assert.StartsWith(
            "The feedback task 'Task_Wait' follows the service task 'Task_Custom'.",
            todo,
            StringComparison.Ordinal
        );
        Assert.Contains("process.currentTask=Task_Wait", todo, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("pdf")]
    [InlineData("subformPdf")]
    public void FeedbackBehindPdfTaskAfterDataTask_GetsOnlyTheDeployWindowWarning(string pdfTaskType)
    {
        // The upgrade puts a PDF task between a data task and a feedback task. A PDF task never waits,
        // so the feedback task waits for the same thing as it did behind the data task.
        var result = Analyze(
            Process(
                Task("Task_1", "data"),
                ServiceTask("PdfTask_Task_1", pdfTaskType),
                Task("Task_Wait", "feedback"),
                Flow("f1", "Task_1", "PdfTask_Task_1"),
                Flow("f2", "PdfTask_Task_1", "Task_Wait")
            )
        );

        Assert.Empty(result.Todos);
        var warning = Assert.Single(result.Findings);
        Assert.Equal("process.feedbackDeployWindow", warning.Code);
        Assert.Equal(UpgradeFindingKind.Warning, warning.Kind);
    }

    [Fact]
    public void FeedbackBehindEFormidlingAfterPdfTask_StillSaysToRemoveIt()
    {
        var result = Analyze(
            Process(
                Task("Task_1", "data"),
                ServiceTask("PdfTask_Task_1", "pdf"),
                ServiceTask("EFormidlingTask_Task_1", "eFormidling"),
                Task("Task_Wait", "feedback"),
                Flow("f1", "Task_1", "PdfTask_Task_1"),
                Flow("f2", "PdfTask_Task_1", "EFormidlingTask_Task_1"),
                Flow("f3", "EFormidlingTask_Task_1", "Task_Wait")
            )
        );

        var decision = Assert.Single(result.Findings);
        Assert.Equal("process.removeReceiptWait", decision.Code);
        Assert.Equal(["Task_Wait", "EFormidlingTask_Task_1"], decision.Evidence.Select(site => site.Symbol));
    }

    [Theory]
    [InlineData("eFormidling", "process.removeReceiptWait")]
    [InlineData("archiveCopy", "process.reviewFeedback")]
    public void FeedbackBehindPdfTask_IsJudgedByTheServiceTaskInFrontOfIt(string serviceTaskType, string code)
    {
        var result = Analyze(
            Process(
                ServiceTask("Task_Send", serviceTaskType),
                Gateway("Gateway_1"),
                ServiceTask("Task_Pdf", "pdf"),
                Task("Task_Wait", "feedback"),
                Flow("f1", "Task_Send", "Gateway_1"),
                Flow("f2", "Gateway_1", "Task_Pdf"),
                Flow("f3", "Task_Pdf", "Task_Wait")
            )
        );

        var decision = Assert.Single(result.Findings);
        Assert.Equal(code, decision.Code);
        Assert.Equal(["Task_Wait", "Task_Send"], decision.Evidence.Select(site => site.Symbol));
    }

    [Fact]
    public void PdfTaskInACycle_Terminates()
    {
        var result = Analyze(
            Process(
                Gateway("Gateway_1"),
                ServiceTask("Task_Pdf", "pdf"),
                Task("Task_Wait", "feedback"),
                Flow("f1", "Gateway_1", "Task_Pdf"),
                Flow("f2", "Task_Pdf", "Gateway_1"),
                Flow("f3", "Gateway_1", "Task_Wait")
            )
        );

        Assert.Empty(result.Todos);
        Assert.Single(result.Warnings);
    }

    [Fact]
    public void MultipleFeedbackTasks_WarnPerPair()
    {
        var result = Analyze(
            Process(
                ServiceTask("Task_Send", "eFormidling"),
                ServiceTask("Task_Archive", "fiksArkiv"),
                Task("Task_Wait1", "feedback"),
                Task("Task_Wait2", "feedback"),
                Flow("f1", "Task_Send", "Task_Wait1"),
                Flow("f2", "Task_Archive", "Task_Wait2")
            )
        );

        Assert.Equal(2, result.Todos.Count);
    }
}
