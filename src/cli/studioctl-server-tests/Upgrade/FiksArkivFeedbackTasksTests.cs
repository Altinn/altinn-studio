using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using static Studioctl.Tests.Upgrade.Bpmn;

namespace Studioctl.Tests.Upgrade;

public sealed class FiksArkivFeedbackTasksTests
{
    private const string Reject = """["equals",["gatewayAction"],"reject"]""";
    private const string NotReject = """["notEquals",["gatewayAction"],"reject"]""";

    private TestApp _app = TestApp.Empty();

    private void Write(string path, string text) => _app = _app.WithFile(path, text.ReplaceLineEndings("\n"));

    private void WriteProcess(string process) => Write(AppPaths.Process, process);

    private async Task<Result> Migrate()
    {
        var migration = new FiksArkivFeedbackTasks();
        var run = await UpgradeRun.Of(_app, migration);
        return new Result(run.Text(AppPaths.Process), [.. run.Step(migration.Id).Findings]);
    }

    private sealed record Result(string Process, IReadOnlyList<Finding> Findings)
    {
        public IReadOnlyList<string> Warnings => Messages(FindingKind.Warning);
        public IReadOnlyList<string> Todos => Messages(FindingKind.Manual);

        public void AssertProcess(string expected) => Assert.Equal(expected.ReplaceLineEndings("\n"), Process);

        private IReadOnlyList<string> Messages(FindingKind kind) =>
            [.. Findings.Where(finding => finding.Kind == kind).Select(finding => finding.Message)];
    }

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
            Flow("f4", "Gateway_Sent", "Task_Wait", NotReject),
            Flow("f5", "Gateway_Sent", "Task_Error", Reject),
            Flow("f6", "Task_Wait", "Gateway_Receipt"),
            Flow("f7", "Gateway_Receipt", "End", NotReject),
            Flow("f8", "Gateway_Receipt", secondRejectTarget, Reject),
            Flow("f9", "Task_Error", "Task_Form"),
            Flow("f10", "Task_Error_2", "Task_Form")
        );

    [Fact]
    public async Task RemovesTheFeedbackTaskAndTheGatewayAfterIt()
    {
        WriteProcess(TemplateProcess());

        var result = await Migrate();

        result.AssertProcess(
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
                Flow("f4", "Gateway_Sent", "End", NotReject),
                Flow("f5", "Gateway_Sent", "Task_Error", Reject),
                Flow("f9", "Task_Error", "Task_Form"),
                Flow("f10", "Task_Error_2", "Task_Form")
            )
        );
        Assert.Equal(
            [
                "Removed the feedback task 'Task_Wait', and the gateway 'Gateway_Receipt' after it, after the Fiks "
                    + "Arkiv service task 'Task_Fiks' in App/config/process/process.bpmn. 'Gateway_Sent' now leads "
                    + "straight to 'End'. In v8 the feedback task held the instance until the receipt arrived. In v9 "
                    + "the Fiks Arkiv task waits for the receipt itself and ends with its error action when the "
                    + "archiving fails, and nothing would move an instance on from the feedback task. Deploy the "
                    + "first v9 version at a quiet time, when no instance is waiting in the feedback task: v9 cannot "
                    + "move those on. To see which are waiting, search the app's instances in Storage with "
                    + "process.currentTask=Task_Wait.",
            ],
            result.Warnings
        );
        Assert.Empty((await Run(result.Process, new FeedbackTasksBehindServiceTasks())).Findings);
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

        result.AssertProcess(
            Process(ServiceTask("Task_Fiks", "fiksArkiv"), EndEvent("End"), Flow("f1", "Task_Fiks", "End"))
        );
        Assert.StartsWith(
            "Removed the feedback task 'Task_Wait' after the Fiks Arkiv service task 'Task_Fiks' in "
                + "App/config/process/process.bpmn. 'Task_Fiks' now leads straight to 'End'.",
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
                Flow("f2", "Gateway_Sent", "Task_Wait", NotReject),
                Flow("f3", "Gateway_Sent", "Task_Error", Reject),
                Flow("f4", "Task_Wait", "Gateway_Receipt"),
                Flow("f5", "Task_Sftp", "Gateway_Receipt"),
                Flow("f6", "Gateway_Receipt", "End", NotReject),
                Flow("f7", "Gateway_Receipt", "Task_Error", Reject)
            )
        );

        var result = await Migrate();

        result.AssertProcess(
            Process(
                ServiceTask("Task_Fiks", "fiksArkiv"),
                Gateway("Gateway_Sent"),
                Task("Task_Sftp", "sftp"),
                Gateway("Gateway_Receipt"),
                Task("Task_Error", "data"),
                EndEvent("End"),
                Flow("f1", "Task_Fiks", "Gateway_Sent"),
                Flow("f2", "Gateway_Sent", "Gateway_Receipt", NotReject),
                Flow("f3", "Gateway_Sent", "Task_Error", Reject),
                Flow("f5", "Task_Sftp", "Gateway_Receipt"),
                Flow("f6", "Gateway_Receipt", "End", NotReject),
                Flow("f7", "Gateway_Receipt", "Task_Error", Reject)
            )
        );
        Assert.StartsWith(
            "Removed the feedback task 'Task_Wait' after the Fiks Arkiv service task 'Task_Fiks' in "
                + "App/config/process/process.bpmn. 'Gateway_Sent' now leads straight to 'Gateway_Receipt'.",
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

        result.AssertProcess(process);
        Assert.Empty(result.Findings);
    }

    [Fact]
    public async Task LeavesAFeedbackTaskAfterAnotherServiceTask()
    {
        var process = TemplateProcess(fiksType: "eFormidling");
        WriteProcess(process);

        var result = await Migrate();

        result.AssertProcess(process);
        Assert.Empty(result.Findings);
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
        Write("App/" + file, content);

        var result = await Migrate();

        result.AssertProcess(process);
        Assert.Empty(result.Findings);
    }

    [Fact]
    public async Task LeavesItWhenTheErrorActionIsNotReject()
    {
        var process = TemplateProcess();
        WriteProcess(process);
        Write(
            "App/appsettings.json",
            """
            {
              // The error action
              "FiksArkivSettings": { "ErrorHandling": { "Action": "archiveError" } },
            }
            """
        );

        var result = await Migrate();

        result.AssertProcess(process);
        Assert.StartsWith(
            "Left the feedback task 'Task_Wait' after the Fiks Arkiv service task 'Task_Fiks' in "
                + "App/config/process/process.bpmn: errorHandling.action in App/appsettings.json is 'archiveError'",
            Assert.Single(result.Todos),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task ReadsTheErrorActionOfTheFiksArkivSection()
    {
        var process = TemplateProcess();
        WriteProcess(process);
        Write(
            "App/appsettings.json",
            """
            {
              "Other": { "ErrorHandling": { "Action": "reject" } },
              "FiksArkivSettings": { "ErrorHandling": { "Action": "archive_failed" } }
            }
            """
        );

        var result = await Migrate();

        result.AssertProcess(process);
        Assert.Contains("is 'archive_failed'", Assert.Single(result.Todos), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LeavesItWhenCodeSetsTheFiksArkivConfiguration()
    {
        var process = TemplateProcess();
        WriteProcess(process);
        Write("App/appsettings.json", """{ "FiksArkivSettings": { "ErrorHandling": { "Action": "reject" } } }""");
        Write(
            "App/Program.cs",
            """
            services
                .AddFiksArkiv()
                .WithFiksArkivConfig(settings => settings.ErrorHandling = new() { Action = "archive_failed" });
            """
        );

        var result = await Migrate();

        result.AssertProcess(process);
        Assert.StartsWith(
            "Left the feedback task 'Task_Wait' after the Fiks Arkiv service task 'Task_Fiks' in "
                + "App/config/process/process.bpmn: App/Program.cs sets the Fiks Arkiv configuration in code",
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
                "<bpmn:textAnnotation id=\"Note\" />\n"
                    + "<bpmn:association id=\"Association_1\" sourceRef=\"Task_Wait\" targetRef=\"Note\" />\n"
                    + "  </bpmn:process>",
                StringComparison.Ordinal
            );
        WriteProcess(process);

        var result = await Migrate();

        result.AssertProcess(process);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task RemovesItWhenTheErrorActionIsReject()
    {
        WriteProcess(TemplateProcess());
        Write("App/appsettings.json", """{ "FiksArkivSettings": { "errorHandling": { "action": "reject" } } }""");

        var result = await Migrate();

        Assert.Single(result.Warnings);
    }

    [Fact]
    public async Task RemovesItWhenTheSectionTheCodeNamesRejects()
    {
        WriteProcess(TemplateProcess());
        Write(
            "App/appsettings.json",
            """
            {
              "FiksArkivSettings": { "ErrorHandling": { "Action": "archive_failed" } },
              "app-FiksArkivSettings": { "ErrorHandling": { "Action": "reject" } }
            }
            """
        );
        Write(
            "App/Program.cs",
            """
            using Altinn.App.Clients.Fiks.Extensions;

            services.AddFiksArkiv().WithFiksArkivConfig("app-FiksArkivSettings");
            """
        );

        var result = await Migrate();

        Assert.Empty(result.Todos);
        Assert.Single(result.Warnings);
    }

    [Fact]
    public async Task ReadsTheErrorActionOfTheSectionTheCodeNames()
    {
        var process = TemplateProcess();
        WriteProcess(process);
        Write(
            "App/appsettings.json",
            """
            {
              "FiksArkivSettings": { "ErrorHandling": { "Action": "reject" } },
              "App": { "Fiks": { "ErrorHandling": { "Action": "archive_failed" } } }
            }
            """
        );
        Write(
            "App/Program.cs",
            """
            using Altinn.App.Clients.Fiks.Extensions;

            services.AddFiksArkiv().WithFiksArkivConfig("App:Fiks");
            """
        );

        var result = await Migrate();

        result.AssertProcess(process);
        Assert.Contains("is 'archive_failed'", Assert.Single(result.Todos), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("services.Configure<FiksArkivSettings>(settings => settings.AutoSend = null);")]
    [InlineData("services.PostConfigure<Altinn.App.Clients.Fiks.FiksArkiv.Models.FiksArkivSettings>(_ => { });")]
    [InlineData("services.AddOptions<FiksArkivSettings>().BindConfiguration(\"Other\");")]
    public async Task LeavesItWhenCodeSetsTheSettingsAsOptions(string code)
    {
        var process = TemplateProcess();
        WriteProcess(process);
        Write("App/Program.cs", code);

        var result = await Migrate();

        result.AssertProcess(process);
        Assert.Contains("App/Program.cs sets the Fiks Arkiv configuration in code", Assert.Single(result.Todos));
    }

    [Fact]
    public async Task RemovesItAfterATaskTheUpgradeMakesAServiceTask()
    {
        WriteProcess(
            Process(
                StartEvent("Start"),
                Task("Task_Form", "data"),
                Task("Task_Fiks", "fiksArkiv"),
                Task("Task_Wait", "feedback"),
                EndEvent("End"),
                Flow("f1", "Start", "Task_Form"),
                Flow("f2", "Task_Form", "Task_Fiks"),
                Flow("f3", "Task_Fiks", "Task_Wait"),
                Flow("f4", "Task_Wait", "End")
            )
        );

        var run = await UpgradeRun.Of(V8App.Upgradable(_app), [.. new V8ToV9Upgrade().Migrations()]);

        Assert.Equal("process.removedReceiptWait", Assert.Single(run.Step("app.fiksArkivFeedbackTasks").Findings).Code);
        Assert.DoesNotContain("Task_Wait", run.Text(AppPaths.Process), StringComparison.Ordinal);
    }
}
