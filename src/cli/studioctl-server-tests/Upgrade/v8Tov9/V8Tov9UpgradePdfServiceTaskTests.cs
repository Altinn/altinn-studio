using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade;
using static Studioctl.Tests.Upgrade.v8Tov9.BpmnBuilder;
using static Studioctl.Tests.Upgrade.v8Tov9.PolicyXmlBuilder;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>
/// End-to-end check of the PDF service task step's inputs and consumers: it reads the app's code and the layouts
/// the layout-set conversion moved to task folders, and the policy step after it finds a PDF task the step put on
/// the sign branch of a gateway. The csproj upgrade and semantic analysis are skipped so the run stays offline.
/// </summary>
public sealed class V8Tov9UpgradePdfServiceTaskTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task Upgrade_KeepsCreatedDataTypesPdfs_AndExtendsThePolicyToThePdfTaskOnTheSignBranch()
    {
        // Task_1's model is auto-created, Task_2's signing model is created by the app's code, Task_3's entry model
        // by a Subform in Task_1, and nothing creates Task_3's notes model.
        _app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web"><ItemGroup>
              <PackageReference Include="Altinn.App.Api" Version="9.0.0" />
              <PackageReference Include="Altinn.App.Core" Version="9.0.0" />
            </ItemGroup></Project>
            """
        );
        _app.Write(
            "logic/SigningModelCreator.cs",
            """
            public class SigningModelCreator
            {
                public void Create(IInstanceDataMutator mutator) => mutator.AddFormDataElement("signing", new object());
            }
            """
        );
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(
                FormDataType("model", "Task_1", enablePdfCreation: true),
                FormDataType("signing", "Task_2", enablePdfCreation: true, autoCreate: false),
                FormDataType("entry", "Task_3", enablePdfCreation: true, autoCreate: false),
                FormDataType("notes", "Task_4", enablePdfCreation: true, autoCreate: false)
            )
        );
        _app.Write(
            "config/process/process.bpmn",
            Process(
                StartEvent("StartEvent_1"),
                Task("Task_1", "data"),
                Task("Task_2", "signing", ["sign", "reject"]),
                Gateway("Gateway_1"),
                Task("Task_3", "data"),
                Task("Task_4", "data"),
                EndEvent("EndEvent_1"),
                Flow("Flow_start", "StartEvent_1", "Task_1"),
                Flow("Flow_1", "Task_1", "Task_2"),
                Flow("Flow_to_gw", "Task_2", "Gateway_1"),
                ConditionalFlow("Flow_sign", "Gateway_1", "Task_3", """["equals",["gatewayAction"],"sign"]"""),
                ConditionalFlow("Flow_reject", "Gateway_1", "Task_1", """["equals",["gatewayAction"],"reject"]"""),
                Flow("Flow_3", "Task_3", "Task_4"),
                Flow("Flow_4", "Task_4", "EndEvent_1")
            )
        );
        _app.Write(
            "ui/layout-sets.json",
            """
            {
              "sets": [
                { "id": "form", "dataType": "model", "tasks": ["Task_1"] },
                { "id": "signing", "dataType": "signing", "tasks": ["Task_2"] },
                { "id": "entries", "dataType": "entry", "type": "subform" },
                { "id": "notes", "dataType": "notes", "tasks": ["Task_3", "Task_4"] }
              ]
            }
            """
        );
        foreach (var set in new[] { "form", "signing", "entries", "notes" })
            _app.Write($"ui/{set}/Settings.json", """{ "pages": { "order": ["Page1"] } }""");
        _app.Write(
            "ui/form/layouts/Page1.json",
            """{ "data": { "layout": [{ "id": "entries", "type": "Subform", "layoutSet": "entries" }] } }"""
        );
        foreach (var set in new[] { "signing", "entries", "notes" })
            _app.Write($"ui/{set}/layouts/Page1.json", """{ "data": { "layout": [] } }""");
        _app.Write(
            "config/authorization/policy.xml",
            Policy(
                Rule(
                    "1",
                    AnyOf(AllOf(SubjectRole("REGNA"))),
                    AnyOf(AllOf(ResourceOrg("ttd"), ResourceApp("myapp"), ResourceTask("Task_2"))),
                    AnyOf(AllOf(Action("read")), AllOf(Action("write")))
                )
            )
        );

        var report = await Upgrade();

        var rendered = report.RenderedSteps;
        var pdfStep = Assert.Single(rendered, step => step.Name == "PDF service tasks");
        Assert.DoesNotContain(pdfStep.Messages, message => message.Status == "TODO");
        Assert.Equal(
            [
                "Skipped PDF service task insertion after task 'Task_4': v8 made its PDF only when the instance had a "
                    + "'notes' element, and nothing in the app creates one.",
                "Put PDF service task 'PdfTask_Task_2' on the sign branch of gateway 'Gateway_1', which routes on "
                    + "gatewayAction after signing task 'Task_2'. As in v8, signing makes the PDF and rejecting does not.",
            ],
            pdfStep.Messages.Where(message => message.Status == "INFO").Select(message => message.Text)
        );

        var process = XDocument.Parse(_app.Read("config/process/process.bpmn"));
        var flows = process
            .Descendants()
            .Where(e => e.Name.LocalName == "sequenceFlow")
            .Select(e => $"{e.Attribute("sourceRef")?.Value} -> {e.Attribute("targetRef")?.Value}")
            .Order(StringComparer.Ordinal);
        Assert.Equal(
            [
                "Gateway_1 -> PdfTask_Task_2",
                "Gateway_1 -> Task_1",
                "PdfTask_Task_1 -> Task_2",
                "PdfTask_Task_2 -> Task_3",
                "PdfTask_Task_3 -> Task_4",
                "StartEvent_1 -> Task_1",
                "Task_1 -> PdfTask_Task_1",
                "Task_2 -> Gateway_1",
                "Task_3 -> PdfTask_Task_3",
                "Task_4 -> EndEvent_1",
            ],
            flows
        );

        var policyStep = Assert.Single(rendered, step => step.Name == "User access to inserted service tasks");
        Assert.Contains(
            policyStep.Messages,
            message => message.Text.Contains("read, write on PdfTask_Task_2", StringComparison.Ordinal)
        );
    }

    [Theory]
    [InlineData("First")]
    [InlineData("Second")]
    public async Task MissingBindingCannotStrandAnAutomaticPdfWithoutItsUi(string unbound)
    {
        _app.WriteSourceApp();
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "First", enablePdfCreation: true))
        );
        _app.Write(
            "config/process/process.bpmn",
            Process(
                StartEvent("Start"),
                Task("First", "data"),
                Task("Second", "data"),
                EndEvent("End"),
                Flow("Flow_start", "Start", "First"),
                Flow("Flow_1", "First", "Second"),
                Flow("Flow_2", "Second", "End")
            )
        );
        var mapping =
            unbound == "First"
                ? """{"sets":[{"id":"form","tasks":["First"]},{"id":"Second","dataType":"model","tasks":["Second"]}]}"""
                : """{"sets":[{"id":"form","dataType":"model","tasks":["First"]},{"id":"Second","tasks":["Second"]}]}""";
        _app.Write("ui/layout-sets.json", mapping);
        _app.Write("ui/form/Settings.json", """{"pages":{"order":["Page"]}}""");
        _app.Write("ui/form/layouts/Page.json", """{"data":{"layout":[]}}""");
        _app.Write("ui/Second/layouts/Page.json", """{"data":{"layout":[]}}""");

        for (var run = 0; run < 2; run++)
        {
            var report = new UpgradeReport();
            Assert.Equal(UpgradeOutcome.Manual, await OfflineUpgrade.Run(_app.Root, report));
            var issue = Assert.Single(report.Findings, f => f.Code == "layouts.missingDataType");
            Assert.Contains($"for task '{unbound}'", issue.Message, StringComparison.Ordinal);
            if (unbound == "First")
                Assert.Equal(_app.ReadBytes("ui/form/Settings.json"), _app.ReadBytes("ui/First/Settings.json"));
            Assert.Equal(mapping, _app.Read("ui/layout-sets.json"));
            Assert.Equal(_app.ReadBytes("ui/form/layouts/Page.json"), _app.ReadBytes("ui/First/layouts/Page.json"));
            Assert.Contains("PdfTask_First", _app.Read("config/process/process.bpmn"), StringComparison.Ordinal);
            Assert.DoesNotContain(
                report.Findings,
                f => f.RuleId == "app.serviceTaskPages" && f.Kind == UpgradeFindingKind.Manual
            );
        }

        _app.Write(
            "ui/layout-sets.json",
            """
            {"sets":[{"id":"form","dataType":"model","tasks":["First"]},{"id":"Second","dataType":"model","tasks":["Second"]}]}
            """
        );
        var completed = await Upgrade();
        Assert.DoesNotContain(
            completed.Findings,
            f => f.RuleId == "layouts.tasks" && f.Kind == UpgradeFindingKind.Manual
        );
        Assert.False(File.Exists(Path.Join(_app.Root, "App/ui/layout-sets.json")));
        Assert.False(Directory.Exists(Path.Join(_app.Root, "App/ui/form")));
    }

    [Fact]
    public async Task PdfTaskBeforeAFeedbackTask_LeavesTheFeedbackTaskAsIs()
    {
        // The PDF task the upgrade inserts after a data task never waits, so the feedback task after it gets
        // the same advice as it did behind the data task.
        _app.WriteSourceApp();
        _app.Write(
            "config/applicationmetadata.json",
            Metadata(FormDataType("model", "Task_1", enablePdfCreation: true))
        );
        _app.Write(
            "config/process/process.bpmn",
            Process(
                StartEvent("StartEvent_1"),
                Task("Task_1", "data"),
                Task("Task_2", "feedback"),
                EndEvent("EndEvent_1"),
                Flow("Flow_start", "StartEvent_1", "Task_1"),
                Flow("Flow_1", "Task_1", "Task_2"),
                Flow("Flow_end", "Task_2", "EndEvent_1")
            )
        );
        _app.Write("ui/layout-sets.json", """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""");
        _app.Write("ui/form/Settings.json", """{"pages":{"order":["Page"]}}""");
        _app.Write("ui/form/layouts/Page.json", """{"data":{"layout":[]}}""");

        var report = await Upgrade();

        var process = _app.Read("config/process/process.bpmn");
        Assert.Contains("sourceRef=\"Task_1\" targetRef=\"PdfTask_Task_1\"", process, StringComparison.Ordinal);
        Assert.Contains("sourceRef=\"PdfTask_Task_1\" targetRef=\"Task_2\"", process, StringComparison.Ordinal);
        var feedback = Assert.Single(report.Findings, f => f.RuleId == "app.feedbackTasksBehindServiceTasks");
        Assert.Equal("process.feedbackDeployWindow", feedback.Code);
        Assert.Equal(UpgradeFindingKind.Warning, feedback.Kind);
    }

    private async Task<UpgradeReport> Upgrade()
    {
        var report = new UpgradeReport();
        await OfflineUpgrade.Run(_app.Root, report);

        return report;
    }
}
