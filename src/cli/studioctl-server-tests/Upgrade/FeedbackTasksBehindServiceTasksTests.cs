using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using static Studioctl.Tests.Upgrade.Bpmn;

namespace Studioctl.Tests.Upgrade;

public sealed class FeedbackTasksBehindServiceTasksTests
{
    [Theory]
    [InlineData("eFormidling", "feedback", "eFormidling")]
    [InlineData("fiksArkiv", "feedback", "Fiks Arkiv")]
    [InlineData("eFormidling", "Feedback", "eFormidling")]
    [InlineData("EFormidling", "Feedback", "eFormidling")]
    [InlineData("FiksArkiv", "Feedback", "Fiks Arkiv")]
    public async Task AFeedbackTaskBehindAServiceTaskThatWaitsForAReceiptIsToBeRemoved(
        string type,
        string feedbackType,
        string sender
    )
    {
        var step = await Run(
            Process(
                Task("Task_1", "data"),
                ServiceTask("Task_Send", type),
                Task("Task_Wait", feedbackType),
                Flow("Task_1", "Task_Send"),
                Flow("Task_Send", "Task_Wait")
            ),
            new FeedbackTasksBehindServiceTasks()
        );

        Assert.Equal(StepStatus.Manual, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("process.removeReceiptWait", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Contains($"the {sender} service task 'Task_Send'", finding.Message, StringComparison.Ordinal);
        Assert.Contains("process.currentTask=Task_Wait", finding.Message, StringComparison.Ordinal);
        Assert.Contains(
            "To remove it, point the flow that leads to it at the element after it",
            finding.Message,
            StringComparison.Ordinal
        );
        Assert.Equal(
            [
                new Evidence(AppPath.Parse(AppPaths.Process), 5, "Task_Wait"),
                new Evidence(AppPath.Parse(AppPaths.Process), 4, "Task_Send"),
            ],
            finding.Evidence
        );
    }

    [Fact]
    public async Task AFeedbackTaskBehindAnotherServiceTaskThroughAGatewayIsToBeReviewed()
    {
        var step = await Run(
            Process(
                Task("Task_1", "data"),
                ServiceTask("Task_Pdf", "pdf"),
                Gateway("Gateway_1"),
                Task("Task_Wait", "feedback"),
                Flow("Task_1", "Gateway_1"),
                Flow("Task_Pdf", "Gateway_1"),
                Flow("Gateway_1", "Task_Wait")
            ),
            new FeedbackTasksBehindServiceTasks()
        );

        var finding = Assert.Single(step.Findings);
        Assert.Equal(("process.reviewFeedback", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Contains("'Task_Pdf'", finding.Message, StringComparison.Ordinal);
        Assert.Contains("Deploy the first v9 version at a quiet time", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFeedbackTaskBehindAnythingElseGetsTheAdviceOnWhenToDeploy()
    {
        var step = await Run(
            Process(
                Task("Task_1", "data"),
                ServiceTask("Task_Send", "eFormidling"),
                Task("Task_Wait", "feedback"),
                Flow("Task_Send", "Task_1"),
                Flow("Task_1", "Task_Wait")
            ),
            new FeedbackTasksBehindServiceTasks()
        );

        Assert.Equal(StepStatus.Completed, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("process.feedbackDeployWindow", FindingKind.Warning), (finding.Code, finding.Kind));
        Assert.Contains("'Task_Wait'", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GatewaysThatLeadToEachOtherEndTheWayBack()
    {
        var step = await Run(
            Process(
                Gateway("Gateway_1"),
                Gateway("Gateway_2"),
                Task("Task_Wait", "feedback"),
                Flow("Gateway_1", "Gateway_2"),
                Flow("Gateway_2", "Gateway_1"),
                Flow("Gateway_2", "Task_Wait")
            ),
            new FeedbackTasksBehindServiceTasks()
        );

        Assert.Equal("process.feedbackDeployWindow", Assert.Single(step.Findings).Code);
    }

    [Fact]
    public async Task EachFeedbackTaskIsReportedForEachServiceTaskBeforeIt()
    {
        var step = await Run(
            Process(
                ServiceTask("Send", "eFormidling"),
                ServiceTask("Archive", "fiksArkiv"),
                Gateway("Gateway_1"),
                Task("Wait_1", "feedback"),
                Task("Wait_2", "feedback"),
                Flow("Send", "Gateway_1"),
                Flow("Archive", "Gateway_1"),
                Flow("Gateway_1", "Wait_1"),
                Flow("Archive", "Wait_2")
            ),
            new FeedbackTasksBehindServiceTasks()
        );

        Assert.Equal(
            [("Wait_1", "Send"), ("Wait_1", "Archive"), ("Wait_2", "Archive")],
            step.Findings.Select(finding => (finding.Evidence[0].Symbol, finding.Evidence[1].Symbol))
        );
    }

    [Fact]
    public async Task OnlyAnExclusiveGatewayIsLookedThrough()
    {
        var step = await Run(
            Process(
                ServiceTask("Task_Send", "eFormidling"),
                "<bpmn:parallelGateway id=\"Gateway_1\" />",
                Task("Task_Wait", "feedback"),
                Flow("Task_Send", "Gateway_1"),
                Flow("Gateway_1", "Task_Wait")
            ),
            new FeedbackTasksBehindServiceTasks()
        );

        Assert.Equal("process.feedbackDeployWindow", Assert.Single(step.Findings).Code);
    }

    [Fact]
    public async Task AProcessWithoutAFeedbackTaskHasNothingToSay()
    {
        var step = await Run(
            Process(Task("Task_1", "data"), Task("Task_2", "confirmation"), Flow("Task_1", "Task_2")),
            new FeedbackTasksBehindServiceTasks()
        );

        Assert.Empty(step.Findings);
    }

    [Fact]
    public async Task AnAppWithoutAProcessFileHasNothingToSay()
    {
        var run = await UpgradeRun.Of(TestApp.Empty(), new FeedbackTasksBehindServiceTasks());

        Assert.Empty(run.Step("app.feedbackTasksBehindServiceTasks").Findings);
    }
}
