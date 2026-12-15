using Altinn.Studio.Cli.Upgrade;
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

    /// <summary>
    /// Writes the process with \n line breaks. The fixtures are raw strings, which take the line breaks of this file's
    /// checkout, joined with \n.
    /// </summary>
    private void WriteProcess(string process) => _app.Write(ProcessPath, process.ReplaceLineEndings("\n"));

    /// <summary>Asserts that the process is <paramref name="expected"/>, with \n line breaks as written.</summary>
    private void AssertProcess(string expected)
    {
        var actual = _app.Read(ProcessPath);
        Assert.DoesNotContain('\r', actual);
        Assert.Equal(expected.ReplaceLineEndings("\n"), actual);
    }

    private Task<MigrationResult> Migrate() =>
        System.Threading.Tasks.Task.FromResult(TempAppFolder.Apply(FiksArkivFeedbackTaskMigration.Plan(_app.Root)));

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
        WriteProcess(TemplateProcess());

        var result = await Migrate();

        AssertProcess(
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
            )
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
        WriteProcess(
            Process(
                ServiceTask("Task_Fiks", "fiksArkiv"),
                Task("Task_Wait", "feedback"),
                EndEvent("End"),
                Flow("f1", "Task_Fiks", "Task_Wait"),
                Flow("f2", "Task_Wait", "End")
            )
        );

        var result = await Migrate();

        AssertProcess(Process(ServiceTask("Task_Fiks", "fiksArkiv"), EndEvent("End"), Flow("f1", "Task_Fiks", "End")));
        Assert.StartsWith(
            "Removed the feedback task 'Task_Wait' after the Fiks Arkiv service task 'Task_Fiks' in "
                + "config/process/process.bpmn; 'Task_Fiks' now leads straight to 'End'.",
            Assert.Single(result.Warnings),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task LeadsToTheGatewayAfterItWhenAnotherBranchLeadsThereToo()
    {
        WriteProcess(
            Process(
                ServiceTask("Task_Fiks", "fiksArkiv"),
                Gateway("Gateway_Sent"),
                Task("Task_Wait", "feedback"),
                Task("Task_Sftp", "sftp"),
                Gateway("Gateway_Receipt"),
                Task("Task_Error", "data"),
                EndEvent("End"),
                Flow("f1", "Task_Fiks", "Gateway_Sent"),
                ConditionalFlow("f2", "Gateway_Sent", "Task_Wait", NotReject),
                ConditionalFlow("f3", "Gateway_Sent", "Task_Error", Reject),
                Flow("f4", "Task_Wait", "Gateway_Receipt"),
                Flow("f5", "Task_Sftp", "Gateway_Receipt"),
                ConditionalFlow("f6", "Gateway_Receipt", "End", NotReject),
                ConditionalFlow("f7", "Gateway_Receipt", "Task_Error", Reject)
            )
        );

        var result = await Migrate();

        AssertProcess(
            Process(
                ServiceTask("Task_Fiks", "fiksArkiv"),
                Gateway("Gateway_Sent"),
                Task("Task_Sftp", "sftp"),
                Gateway("Gateway_Receipt"),
                Task("Task_Error", "data"),
                EndEvent("End"),
                Flow("f1", "Task_Fiks", "Gateway_Sent"),
                ConditionalFlow("f2", "Gateway_Sent", "Gateway_Receipt", NotReject),
                ConditionalFlow("f3", "Gateway_Sent", "Task_Error", Reject),
                Flow("f5", "Task_Sftp", "Gateway_Receipt"),
                ConditionalFlow("f6", "Gateway_Receipt", "End", NotReject),
                ConditionalFlow("f7", "Gateway_Receipt", "Task_Error", Reject)
            )
        );
        Assert.StartsWith(
            "Removed the feedback task 'Task_Wait' after the Fiks Arkiv service task 'Task_Fiks' in "
                + "config/process/process.bpmn; 'Gateway_Sent' now leads straight to 'Gateway_Receipt'.",
            Assert.Single(result.Warnings),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task LeavesItWhenTheGatewayAfterItRejectsSomewhereElse()
    {
        var process = TemplateProcess(secondRejectTarget: "Task_Error_2");
        WriteProcess(process);

        var result = await Migrate();

        AssertProcess(process);
        Assert.Empty(result.Messages);
    }

    [Fact]
    public async Task LeavesAFeedbackTaskAfterAnotherServiceTask()
    {
        var process = TemplateProcess(fiksType: "eFormidling");
        WriteProcess(process);

        var result = await Migrate();

        AssertProcess(process);
        Assert.Empty(result.Messages);
    }

    [Theory]
    [InlineData("ui/Task_Wait/Settings.json", "{}")]
    [InlineData("config/applicationmetadata.json", """{ "dataTypes": [{ "id": "receipt", "taskId": "Task_Wait" }] }""")]
    [InlineData(
        "config/applicationmetadata.json",
        """{ "dataTypes": [{ "id": "receipt", "taskIds": ["\u0054ask_Wait"] }] }"""
    )]
    [InlineData("appsettings.json", """{ "FiksArkivSettings": { "Receipt": { "TaskId": "Task_Wait" } } }""")]
    [InlineData("logic/Receipt.cs", """class Receipt { const string Task = "Task_Wait"; }""")]
    [InlineData(
        "config/authorization/policy.xml",
        """<xacml:AttributeValue xmlns:xacml="urn:oasis:names:tc:xacml:3.0:core:schema:wd-17">Task_Wait</xacml:AttributeValue>"""
    )]
    [InlineData(
        "config/authorization/policy.xml",
        """<xacml:AttributeValue xmlns:xacml="urn:oasis:names:tc:xacml:3.0:core:schema:wd-17">&#84;ask_Wait</xacml:AttributeValue>"""
    )]
    [InlineData("config/authorization/policy.xml", "<xacml:Policy>")]
    public async Task LeavesAFeedbackTaskThatSomethingElseNames(string file, string content)
    {
        var process = TemplateProcess();
        WriteProcess(process);
        _app.Write(file, content);

        var result = await Migrate();

        AssertProcess(process);
        Assert.Empty(result.Messages);
    }

    [Fact]
    public async Task LeavesItWhenTheErrorActionIsNotReject()
    {
        var process = TemplateProcess();
        WriteProcess(process);
        _app.Write(
            "appsettings.json",
            """
            {
              // The error action
              "FiksArkivSettings": { "ErrorHandling": { "Action": "archiveError" } },
            }
            """
        );

        var result = await Migrate();

        AssertProcess(process);
        Assert.StartsWith(
            "Left the feedback task 'Task_Wait' after the Fiks Arkiv service task 'Task_Fiks' in "
                + "config/process/process.bpmn: errorHandling.action in appsettings.json is 'archiveError'",
            Assert.Single(result.Todos),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task ReadsTheErrorActionOfTheFiksArkivSection()
    {
        var process = TemplateProcess();
        WriteProcess(process);
        _app.Write(
            "appsettings.json",
            """
            {
              "Other": { "ErrorHandling": { "Action": "reject" } },
              "FiksArkivSettings": { "ErrorHandling": { "Action": "archive_failed" } }
            }
            """
        );

        var result = await Migrate();

        AssertProcess(process);
        Assert.Contains("is 'archive_failed'", Assert.Single(result.Todos), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LeavesItWhenCodeSetsTheFiksArkivConfiguration()
    {
        var process = TemplateProcess();
        WriteProcess(process);
        _app.Write("appsettings.json", """{ "FiksArkivSettings": { "ErrorHandling": { "Action": "reject" } } }""");
        _app.Write(
            "Program.cs",
            """
            services
                .AddFiksArkiv()
                .WithFiksArkivConfig(settings => settings.ErrorHandling = new() { Action = "archive_failed" });
            """
        );

        var result = await Migrate();

        AssertProcess(process);
        Assert.StartsWith(
            "Left the feedback task 'Task_Wait' after the Fiks Arkiv service task 'Task_Fiks' in "
                + "config/process/process.bpmn: Program.cs sets the Fiks Arkiv configuration in code",
            Assert.Single(result.Todos),
            StringComparison.Ordinal
        );
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task LeavesAFeedbackTaskThatAnAssociationNames()
    {
        var process = TemplateProcess()
            .Replace(
                "  </bpmn:process>",
                "    <bpmn:textAnnotation id=\"Note\" />\n"
                    + "    <bpmn:association id=\"Association_1\" sourceRef=\"Task_Wait\" targetRef=\"Note\" />\n"
                    + "  </bpmn:process>",
                StringComparison.Ordinal
            );
        WriteProcess(process);

        var result = await Migrate();

        AssertProcess(process);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task RemovesItWhenTheErrorActionIsReject()
    {
        WriteProcess(TemplateProcess());
        _app.Write("appsettings.json", """{ "FiksArkivSettings": { "errorHandling": { "action": "reject" } } }""");

        var result = await Migrate();

        Assert.Single(result.Warnings);
    }

    [Fact]
    public async Task RemovesItWhenTheSectionTheCodeNamesRejects()
    {
        WriteProcess(TemplateProcess());
        _app.Write(
            "appsettings.json",
            """
            {
              "FiksArkivSettings": { "ErrorHandling": { "Action": "archive_failed" } },
              "app-FiksArkivSettings": { "ErrorHandling": { "Action": "reject" } }
            }
            """
        );
        _app.Write("Program.cs", """services.AddFiksArkiv().WithFiksArkivConfig("app-FiksArkivSettings");""");

        var result = await Migrate();

        Assert.Empty(result.Todos);
        Assert.Single(result.Warnings);
    }

    [Fact]
    public async Task ReadsTheErrorActionOfTheSectionTheCodeNames()
    {
        var process = TemplateProcess();
        WriteProcess(process);
        _app.Write(
            "appsettings.json",
            """
            {
              "FiksArkivSettings": { "ErrorHandling": { "Action": "reject" } },
              "App": { "Fiks": { "ErrorHandling": { "Action": "archive_failed" } } }
            }
            """
        );
        _app.Write("Program.cs", """services.AddFiksArkiv().WithFiksArkivConfig("App:Fiks");""");

        var result = await Migrate();

        AssertProcess(process);
        Assert.Contains("is 'archive_failed'", Assert.Single(result.Todos), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADataFileInBinDoesNotCount()
    {
        WriteProcess(TemplateProcess());
        _app.Write("bin/Debug/config/applicationmetadata.json", """{ "taskId": "Task_Wait" }""");

        var result = await Migrate();

        Assert.Single(result.Warnings);
    }
}
