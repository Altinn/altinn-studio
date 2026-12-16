using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class GeneratedFileContentTypesTests
{
    private const string Id = "app.generatedFileContentTypes";

    private static string Process(params string[] tasks) =>
        "<bpmn:definitions xmlns:bpmn=\"http://www.omg.org/spec/BPMN/20100524/MODEL\" xmlns:altinn=\"http://altinn.no/process\">\n  <bpmn:process id=\"p\">\n"
        + string.Concat(tasks.Select(task => "    " + task + "\n"))
        + "  </bpmn:process>\n</bpmn:definitions>\n";

    private static string Task(string id, string type, string configuration = "", string element = "task") =>
        $"<bpmn:{element} id=\"{id}\"><bpmn:extensionElements><altinn:taskExtension><altinn:taskType>{type}</altinn:taskType>{configuration}</altinn:taskExtension></bpmn:extensionElements></bpmn:{element}>";

    private static string Payment(string id, string receipt) =>
        Task(
            id,
            "payment",
            $"<altinn:paymentConfig><altinn:paymentDataType>info</altinn:paymentDataType><altinn:paymentReceiptPdfDataType>{receipt}</altinn:paymentReceiptPdfDataType></altinn:paymentConfig>"
        );

    private static string Signing(string id, string configuration) =>
        Task(id, "signing", $"<altinn:signatureConfig>{configuration}</altinn:signatureConfig>");

    private static Task<UpgradeRun> Run(string process, string metadata) =>
        UpgradeRun.Of(
            TestApp.Empty().WithFile(AppPaths.Process, process).WithFile(AppPaths.Metadata, metadata),
            new GeneratedFileContentTypes()
        );

    [Fact]
    public async Task AddsPdfToAPaymentReceiptTypeThatAllowsOnlyJson()
    {
        var run = await Run(
            Process(Task("Task_1", "data"), Payment("Task_2", "receipt")),
            """
            {
              "id": "ttd/app",
              "dataTypes": [
                {
                  "id": "info",
                  "allowedContentTypes": [
                    "application/json"
                  ]
                },
                {
                  "id": "receipt",
                  "allowedContentTypes": [
                    "application/json"
                  ],
                  "maxCount": 1
                }
              ]
            }
            """
        );

        Assert.Equal(
            """
            {
              "id": "ttd/app",
              "dataTypes": [
                {
                  "id": "info",
                  "allowedContentTypes": [
                    "application/json"
                  ]
                },
                {
                  "id": "receipt",
                  "allowedContentTypes": [
                    "application/json",
                    "application/pdf"
                  ],
                  "maxCount": 1
                }
              ]
            }
            """,
            run.Text(AppPaths.Metadata)
        );
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("metadata.addedContentType", FindingKind.Changed), (finding.Code, finding.Kind));
        Assert.Contains("application/pdf", finding.Message, StringComparison.Ordinal);
        Assert.Contains("'receipt'", finding.Message, StringComparison.Ordinal);
        Assert.Contains("payment task 'Task_2'", finding.Message, StringComparison.Ordinal);
        Assert.Equal(
            [
                new Evidence(AppPath.Parse(AppPaths.Metadata), 10, "receipt"),
                new Evidence(AppPath.Parse(AppPaths.Process), 4, "Task_2"),
            ],
            finding.Evidence
        );
    }

    [Fact]
    public async Task OneAdditionNamesEveryTaskThatStoresTheFile()
    {
        var run = await Run(
            Process(Payment("First", "out"), Payment("Second", "out")),
            """{"dataTypes":[{"id":"out","allowedContentTypes":["text/plain"]}]}"""
        );

        Assert.Equal(
            """{"dataTypes":[{"id":"out","allowedContentTypes":["text/plain","application/pdf"]}]}""",
            run.Text(AppPaths.Metadata)
        );
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Contains("payment task 'First' and the receipt of payment task 'Second'", finding.Message);
        Assert.Equal(3, finding.Evidence.Count);
    }

    [Fact]
    public async Task AddsPdfAndJsonToTheDataTypesOfASigningTask()
    {
        var run = await Run(
            Process(
                Signing(
                    "Task_3",
                    "<altinn:signingPdfDataType>signed</altinn:signingPdfDataType><altinn:signeeProviderId>signees</altinn:signeeProviderId><altinn:signeeStatesDataTypeId>states</altinn:signeeStatesDataTypeId>"
                )
            ),
            """{ "dataTypes": [{ "id": "signed", "allowedContentTypes": ["text/plain"] }, { "id": "states", "allowedContentTypes": ["text/plain"] }] }"""
        );

        Assert.Equal(
            """{ "dataTypes": [{ "id": "signed", "allowedContentTypes": ["text/plain","application/pdf"] }, { "id": "states", "allowedContentTypes": ["text/plain","application/json"] }] }""",
            run.Text(AppPaths.Metadata)
        );
        Assert.Collection(
            run.Step(Id).Findings,
            pdf => Assert.Contains("the PDF of signing task 'Task_3'", pdf.Message, StringComparison.Ordinal),
            states =>
                Assert.Contains("the signee states of signing task 'Task_3'", states.Message, StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task ASigningTaskWithoutASigneeProviderKeepsNoSigneeStates()
    {
        var metadata = """{ "dataTypes": [{ "id": "states", "allowedContentTypes": ["text/plain"] }] }""";

        var run = await Run(
            Process(Signing("Task_3", "<altinn:signeeStatesDataTypeId>states</altinn:signeeStatesDataTypeId>")),
            metadata
        );

        Assert.Equal(metadata, run.Text(AppPaths.Metadata));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Theory]
    [InlineData("pdf", "the PDF of PDF service task 'Task_Pdf'")]
    [InlineData("subformPdf", "the PDFs of subform PDF service task 'Task_Pdf'")]
    public async Task AddsPdfToRefDataAsPdfForAPdfServiceTask(string type, string what)
    {
        var run = await Run(
            Process(Task("Task_1", "data"), Task("Task_Pdf", type, element: "serviceTask")),
            """{ "dataTypes": [{ "id": "ref-data-as-pdf", "allowedContentTypes": ["application/octet-stream"] }] }"""
        );

        Assert.Equal(
            """{ "dataTypes": [{ "id": "ref-data-as-pdf", "allowedContentTypes": ["application/octet-stream","application/pdf"] }] }""",
            run.Text(AppPaths.Metadata)
        );
        Assert.Contains(what, Assert.Single(run.Step(Id).Findings).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"allowedContentTypes\": []")]
    [InlineData("\"allowedContentTypes\": null")]
    [InlineData("\"maxCount\": 1")]
    [InlineData("\"allowedContentTypes\": [\"application/pdf\"]")]
    [InlineData("\"allowedContentTypes\": [\"application/json\", \"application/pdf\"]")]
    public async Task LeavesADataTypeThatAllowsAnyOrTheContentTypeAsItIs(string property)
    {
        var metadata = $$"""{ "dataTypes": [{ "id": "receipt", {{property}} }] }""";

        var run = await Run(Process(Payment("Task_2", "receipt")), metadata);

        Assert.Equal(metadata, run.Text(AppPaths.Metadata));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Theory]
    [InlineData("customPayment")]
    [InlineData("Payment")]
    [InlineData(" payment ")]
    public async Task ATaskTypeTheAppLibraryDoesNotHaveStoresNothing(string type)
    {
        var metadata = """{ "dataTypes": [{ "id": "receipt", "allowedContentTypes": ["application/json"] }] }""";

        var run = await Run(
            Process(
                Task(
                    "Task_2",
                    type,
                    "<altinn:paymentConfig><altinn:paymentReceiptPdfDataType>receipt</altinn:paymentReceiptPdfDataType></altinn:paymentConfig>"
                )
            ),
            metadata
        );

        Assert.Equal(metadata, run.Text(AppPaths.Metadata));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task OnlyTheFirstDataTypeWithTheIdIsWhereTheFileIsStored()
    {
        var metadata =
            """{ "dataTypes": [{ "id": "receipt" }, { "id": "receipt", "allowedContentTypes": ["text/plain"] }] }""";

        var run = await Run(Process(Payment("Task_2", "receipt")), metadata);

        Assert.Equal(metadata, run.Text(AppPaths.Metadata));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task ADataTypeThatDoesNotParseIsLeftToTheCheckAndAnotherIsStillExtended()
    {
        var run = await UpgradeRun.Of(
            TestApp
                .Empty()
                .WithFile(AppPaths.Process, Process(Payment("First", "a"), Payment("Second", "b")))
                .WithFile(
                    AppPaths.Metadata,
                    """{"dataTypes":[{"id":"a","allowedContentTypes":[false]},{"id":"b","allowedContentTypes":["text/plain"]}]}"""
                ),
            new DataTypes(),
            new GeneratedFileContentTypes()
        );

        Assert.Equal(
            """{"dataTypes":[{"id":"a","allowedContentTypes":[false]},{"id":"b","allowedContentTypes":["text/plain","application/pdf"]}]}""",
            run.Text(AppPaths.Metadata)
        );
        Assert.Contains("'b'", Assert.Single(run.Step(Id).Findings).Message, StringComparison.Ordinal);
        Assert.Equal(
            "/dataTypes/0/allowedContentTypes/0",
            Assert.Single(run.Step("app.dataTypes").Findings).Evidence[0].Symbol
        );
    }

    [Fact]
    public async Task ReadsTheTasksAsTheMigrationsBeforeItLeaveThem()
    {
        var run = await UpgradeRun.Of(
            TestApp
                .Empty()
                .WithFile(AppPaths.Process, Process(Task("Task_Pdf", "pdf")))
                .WithFile(
                    AppPaths.Metadata,
                    """{"dataTypes":[{"id":"ref-data-as-pdf","allowedContentTypes":["text/plain"]}]}"""
                ),
            new ServiceTaskElements(),
            new GeneratedFileContentTypes()
        );

        Assert.Equal(
            """{"dataTypes":[{"id":"ref-data-as-pdf","allowedContentTypes":["text/plain","application/pdf"]}]}""",
            run.Text(AppPaths.Metadata)
        );
    }

    [Fact]
    public async Task HasNothingToSayWithoutAProcessOrMetadata()
    {
        var run = await UpgradeRun.Of(
            TestApp.Empty().WithFile(AppPaths.Process, Process(Payment("Task_2", "receipt"))),
            new GeneratedFileContentTypes()
        );

        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task LeavesRefDataAsPdfAloneWithoutAPdfServiceTask()
    {
        const string metadata =
            """{ "dataTypes": [{ "id": "ref-data-as-pdf", "allowedContentTypes": ["application/json"] }] }""";

        var run = await Run(Process(Task("Task_1", "data")), metadata);

        Assert.Equal(metadata, run.Text(AppPaths.Metadata));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task ReadsTheFirstReceiptElementAndLeavesRepeatedAllowedContentTypesToTheCheck()
    {
        const string metadata = """
            {
              "dataTypes": [
                { "id": "first", "allowedContentTypes": ["application/pdf"], "AllowedContentTypes": ["text/plain"] },
                { "id": "second", "allowedContentTypes": ["text/plain"] }
              ]
            }
            """;
        var process = Process(
            Task(
                "Task_2",
                "payment",
                "<altinn:paymentConfig>"
                    + "<altinn:paymentReceiptPdfDataType>first</altinn:paymentReceiptPdfDataType>"
                    + "<altinn:paymentReceiptPdfDataType>second</altinn:paymentReceiptPdfDataType>"
                    + "</altinn:paymentConfig>"
            )
        );

        var run = await UpgradeRun.Of(
            TestApp.Empty().WithFile(AppPaths.Process, process).WithFile(AppPaths.Metadata, metadata),
            new DataTypes(),
            new GeneratedFileContentTypes()
        );

        Assert.Equal(metadata, run.Text(AppPaths.Metadata));
        Assert.Empty(run.Step(Id).Findings);
        Assert.Equal(
            "/dataTypes/0/allowedContentTypes",
            Assert.Single(run.Step("app.dataTypes").Findings).Evidence[0].Symbol
        );
    }

    [Fact]
    public async Task AnUnreadableProcessBlocksTheMigration()
    {
        const string metadata =
            """{ "dataTypes": [{ "id": "receipt", "allowedContentTypes": ["application/json"] }] }""";

        var run = await Run("<bpmn:definitions", metadata);

        Assert.Equal("file.unreadable", Assert.Single(run.Step("app.read").Findings).Code);
        Assert.Equal(StepStatus.Blocked, run.Step(Id).Status);
        Assert.Equal(metadata, run.Text(AppPaths.Metadata));
    }
}
