using System;
using System.Linq;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using static ProcessFixture;
using Assert = Xunit.Assert;

public sealed class ProcessDocumentTests
{
    private static FormsProcessDocument Document(string text)
    {
        Assert.True(FormsProcessDocument.TryParse(TextContent.From(text).Encode(), out var document, out _));
        return document;
    }

    private static FormsProcessDocument Process(params string[] tasks) =>
        ProcessFixture.Process(["<bpmn:startEvent id=\"start\" />", .. tasks]);

    [Fact]
    public void ADocumentGivesTheTasksOfTheProcessAsPlacesInTheOrderTheyAreWritten()
    {
        var document = Process(
            Typed("Task_1", "data"),
            Typed("Task_2", "pdf", "serviceTask"),
            "<bpmn:endEvent id=\"end\" />"
        );

        Assert.Empty(document.Problems);
        Assert.Equal([0, 1], document.Tasks.Select(task => task.Index));
        Assert.Equal([4, 5], document.Tasks.Select(task => task.Range.Start.Line));
    }

    [Fact]
    public void ADocumentGivesTheEndEventsOfTheProcessAndV9ParsesTheirIds()
    {
        var document = Process(
            Typed("Task_1", "data"),
            "<bpmn:endEvent id=\"End_1\" />",
            "<bpmn:endEvent />",
            "<bpmn:endEvent id=\"End_2\" />"
        );
        var v9 = new V9ProcessParser(document);

        Assert.Equal([0, 1, 2], document.EndEvents.Select(endEvent => endEvent.Index));
        Assert.Equal([5, 6, 7], document.EndEvents.Select(endEvent => endEvent.Range.Start.Line));
        Assert.True(v9.TryParse(document.EndEvents[0], out var first, out _));
        Assert.Equal("End_1", first.Id);
        Assert.False(v9.TryParse(document.EndEvents[1], out _, out var problem));
        Assert.Equal(
            (nameof(AppFileProblemKind.Missing), "/definitions/process/endEvent[2]/@id"),
            (problem.Kind.ToString(), problem.Path)
        );
        Assert.True(v9.TryParse(document.EndEvents[2], out var last, out _));
        Assert.Equal("End_2", last.Id);
        Assert.Throws<ArgumentException>(() =>
            new V9ProcessParser(Process()).TryParse(document.EndEvents[0], out _, out _)
        );
    }

    [Theory]
    [InlineData("<root />", nameof(AppFileProblemKind.WrongType), "/")]
    [InlineData(
        "<bpmn:definitions xmlns:bpmn=\"http://www.omg.org/spec/BPMN/20100524/MODEL\" />",
        nameof(AppFileProblemKind.Missing),
        "/definitions/process"
    )]
    [InlineData(
        "<d:definitions xmlns:d=\"http://www.omg.org/spec/BPMN/20100524/MODEL\"><d:process/><d:process/></d:definitions>",
        nameof(AppFileProblemKind.Repeated),
        "/definitions/process"
    )]
    public void AProcessThatCannotBeFoundIsAProblemOfTheDocument(string text, string kind, string path)
    {
        var document = Document(text);

        Assert.Empty(document.Tasks);
        var problem = Assert.Single(document.Problems);
        Assert.Equal((kind, path), (problem.Kind.ToString(), problem.Path));
    }

    [Fact]
    public void AFileThatIsNotXmlHasNoDocument()
    {
        Assert.False(FormsProcessDocument.TryParse(TextContent.From("<a><b></a>").Encode(), out _, out var error));
        Assert.Equal(1, Assert.IsType<AppFileError.NotXml>(error).Position.Line);
        Assert.False(FormsProcessDocument.TryParse([0xFF], out _, out var notUtf8));
        Assert.IsType<AppFileError.NotUtf8>(notUtf8);
        Assert.False(
            FormsProcessDocument.TryParse(
                TextContent.From("<!DOCTYPE definitions><definitions/>").Encode(),
                out _,
                out var dtd
            )
        );
        Assert.IsType<AppFileError.NotXml>(dtd);
    }

    [Fact]
    public void V8ReadsATaskWithOrWithoutATypeAndV9OnlyWithOne()
    {
        var document = Process(Typed("Task_1", " data "), "<bpmn:task id=\"Task_2\" />", Typed("Task_3", " "));
        var v8 = new V8ProcessParser(document);
        var v9 = new V9ProcessParser(document);

        Assert.True(v8.TryParse(document.Tasks[0], out var typed, out _));
        Assert.Equal(
            ("Task_1", " data ", nameof(ProcessTaskElement.Task)),
            (typed.Id, typed.TaskType, typed.Element.ToString())
        );
        Assert.True(v9.TryParse(document.Tasks[0], out var typedInV9, out _));
        Assert.Equal(("Task_1", " data "), (typedInV9.Id, typedInV9.TaskType));

        foreach (var untyped in new[] { document.Tasks[1], document.Tasks[2] })
        {
            Assert.True(v8.TryParse(untyped, out var read, out _));
            Assert.Null(read.TaskType);
            Assert.False(v9.TryParse(untyped, out _, out var problem));
            Assert.Equal(nameof(AppFileProblemKind.Missing), problem.Kind.ToString());
            Assert.EndsWith("/taskType", problem.Path, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void V9ReadsATypeTheAppCarriesOutItselfOnlyOnAServiceTask()
    {
        var document = Process(
            Typed("Task_1", "pdf"),
            Typed("Task_2", "pdf", "serviceTask"),
            Typed("Task_3", "custom")
        );
        var v8 = new V8ProcessParser(document);
        var v9 = new V9ProcessParser(document);

        Assert.True(v8.TryParse(document.Tasks[0], out var inV8, out _));
        Assert.Equal(("pdf", nameof(ProcessTaskElement.Task)), (inV8.TaskType, inV8.Element.ToString()));
        Assert.False(v9.TryParse(document.Tasks[0], out _, out var problem));
        Assert.Equal(
            (nameof(AppFileProblemKind.WrongType), "/definitions/process/task[1]"),
            (problem.Kind.ToString(), problem.Path)
        );
        Assert.True(v9.TryParse(document.Tasks[1], out var service, out _));
        Assert.Equal(nameof(ProcessTaskElement.ServiceTask), service.Element.ToString());
        Assert.True(v9.TryParse(document.Tasks[2], out _, out _));
    }

    [Theory]
    [InlineData("<bpmn:task />", nameof(AppFileProblemKind.Missing), "/definitions/process/task[2]/@id")]
    [InlineData("<bpmn:task id=\"\" />", nameof(AppFileProblemKind.Missing), "/definitions/process/task[2]/@id")]
    [InlineData(
        "<bpmn:task id=\"t\"><bpmn:extensionElements><altinn:taskExtension><altinn:taskType>a</altinn:taskType><altinn:taskType>b</altinn:taskType></altinn:taskExtension></bpmn:extensionElements></bpmn:task>",
        nameof(AppFileProblemKind.Repeated),
        "/definitions/process/task[2]/taskType"
    )]
    public void ATaskThatDoesNotParseGivesAProblemAndDoesNotKeepTheOthersBack(string task, string kind, string path)
    {
        var document = Process(Typed("first", "data"), task, Typed("last", "data"));
        var v8 = new V8ProcessParser(document);

        Assert.False(v8.TryParse(document.Tasks[1], out _, out var problem));
        Assert.Equal((kind, path), (problem.Kind.ToString(), problem.Path));
        Assert.False(new V9ProcessParser(document).TryParse(document.Tasks[1], out _, out var inV9));
        Assert.Equal(problem, inV9);
        Assert.True(v8.TryParse(document.Tasks[0], out _, out _));
        Assert.True(v8.TryParse(document.Tasks[2], out _, out _));
    }

    [Fact]
    public void V7ReadTheTaskTypeFromAnAttribute()
    {
        var document = Document(
            $"<bpmn:definitions {Namespaces} xmlns:old=\"http://altinn.no\"><bpmn:process>"
                + "<bpmn:task id=\"a\" old:tasktype=\" data \" /><bpmn:task id=\"b\" tasktype=\"data\" /><bpmn:task id=\"c\" old:tasktype=\"\" />"
                + "</bpmn:process></bpmn:definitions>"
        );
        var v7 = new V7ProcessParser(document);

        Assert.Equal(["data", null, null], document.Tasks.Select(v7.TaskType));
    }

    [Fact]
    public void ATaskTypeIsWrittenWithTheElementsThatHoldItWhenTheTaskHasNone()
    {
        var document = Document(
            $"""
            <bpmn:definitions {Namespaces}>
              <bpmn:process id="p">
                <bpmn:task id="none" name="A">
                  <bpmn:incoming>Flow_1</bpmn:incoming>
                </bpmn:task>
                <bpmn:task id="empty" />
                <bpmn:task id="extensions">
                  <bpmn:extensionElements>
                    <other:thing xmlns:other="urn:other" />
                  </bpmn:extensionElements>
                </bpmn:task>
                <bpmn:task id="extension">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:actions />
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:task>
                <bpmn:task id="typed">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType> </altinn:taskType>
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:task>
              </bpmn:process>
            </bpmn:definitions>
            """
        );
        var edit = document.Edit();
        var writer = new V9ProcessWriter(edit);

        foreach (var task in document.Tasks)
        {
            writer.SetTaskType(task, "data");
        }

        Assert.Equal(
            $"""
            <bpmn:definitions {Namespaces}>
              <bpmn:process id="p">
                <bpmn:task id="none" name="A">
                  <bpmn:incoming>Flow_1</bpmn:incoming>
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>data</altinn:taskType>
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:task>
                <bpmn:task id="empty">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>data</altinn:taskType>
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:task>
                <bpmn:task id="extensions">
                  <bpmn:extensionElements>
                    <other:thing xmlns:other="urn:other" />
                    <altinn:taskExtension>
                      <altinn:taskType>data</altinn:taskType>
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:task>
                <bpmn:task id="extension">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:actions />
                      <altinn:taskType>data</altinn:taskType>
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:task>
                <bpmn:task id="typed">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>data</altinn:taskType>
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:task>
              </bpmn:process>
            </bpmn:definitions>
            """,
            edit.ToContent().Value
        );
        var after = Document(edit.ToContent().Value);
        var v9 = new V9ProcessParser(after);
        Assert.All(after.Tasks, task => Assert.True(v9.TryParse(task, out var read, out _) && read.TaskType == "data"));
    }

    [Fact]
    public void ATaskTypeIsWrittenWithThePrefixesTheFileHasAndANamespaceItLacksIsDeclared()
    {
        var document = Document(
            "<definitions xmlns=\"http://www.omg.org/spec/BPMN/20100524/MODEL\">\r\n\t<process>\r\n\t\t<task id=\"a\">\r\n\t\t</task>\r\n\t</process>\r\n</definitions>"
        );
        var edit = document.Edit();

        new V9ProcessWriter(edit).SetTaskType(document.Tasks[0], "data");

        Assert.Equal(
            "<definitions xmlns=\"http://www.omg.org/spec/BPMN/20100524/MODEL\">\r\n\t<process>\r\n\t\t<task id=\"a\">\r\n"
                + "\t\t  <extensionElements>\r\n"
                + "\t\t    <altinn:taskExtension xmlns:altinn=\"http://altinn.no/process\">\r\n"
                + "\t\t      <altinn:taskType>data</altinn:taskType>\r\n"
                + "\t\t    </altinn:taskExtension>\r\n"
                + "\t\t  </extensionElements>\r\n"
                + "\t\t</task>\r\n\t</process>\r\n</definitions>",
            edit.ToContent().Value
        );
    }

    [Fact]
    public void ATaskIsWrittenAsAServiceTaskWithEverythingElseAsItIs()
    {
        var document = Process(Typed("Task_1", "pdf"), Typed("Task_2", "data"));
        var edit = document.Edit();
        var writer = new V9ProcessWriter(edit);

        writer.SetElement(document.Tasks[0], ProcessTaskElement.ServiceTask);
        writer.SetElement(document.Tasks[1], ProcessTaskElement.Task);

        Assert.Equal(
            Process(Typed("Task_1", "pdf", "serviceTask"), Typed("Task_2", "data")).Content.Value,
            edit.ToContent().Value
        );
    }

    [Fact]
    public void AWriterRefusesATaskOfAnotherDocument()
    {
        var document = Process(Typed("a", "data"));
        var other = Process(Typed("a", "data"));
        var writer = new V9ProcessWriter(document.Edit());

        Assert.Throws<ArgumentException>(() => writer.SetTaskType(other.Tasks[0], "data"));
        Assert.Throws<ArgumentException>(() => writer.SetElement(other.Tasks[0], ProcessTaskElement.ServiceTask));
        Assert.Throws<ArgumentException>(() => new V8ProcessParser(document).TryParse(other.Tasks[0], out _, out _));
        Assert.Throws<ArgumentException>(() => new V7ProcessParser(document).TaskType(other.Tasks[0]));
    }

    [Fact]
    public void ADocumentGivesTheSequenceFlowsAndExclusiveGatewaysAsPlacesThatV9Parses()
    {
        var document = Process(
            "<bpmn:sequenceFlow id=\"f1\" sourceRef=\"start\" targetRef=\"g\" />",
            "<bpmn:exclusiveGateway id=\"g\" />",
            "<bpmn:parallelGateway id=\"p\" />",
            "<bpmn:sequenceFlow sourceRef=\"g\" targetRef=\"end\" />",
            "<bpmn:sequenceFlow id=\"f3\" targetRef=\"end\" />",
            "<bpmn:exclusiveGateway />"
        );
        var v9 = new V9ProcessParser(document);

        Assert.Equal([4, 7, 8], document.SequenceFlows.Select(flow => flow.Range.Start.Line));
        Assert.Equal([5, 9], document.ExclusiveGateways.Select(gateway => gateway.Range.Start.Line));
        Assert.True(v9.TryParse(document.SequenceFlows[0], out var first, out _));
        Assert.Equal(("start", "g"), (first.Source, first.Target));
        Assert.True(v9.TryParse(document.SequenceFlows[1], out var second, out _));
        Assert.Equal(("g", "end"), (second.Source, second.Target));
        Assert.False(v9.TryParse(document.SequenceFlows[2], out _, out var noSource));
        Assert.Equal(
            (nameof(AppFileProblemKind.Missing), "/definitions/process/sequenceFlow[3]/@sourceRef"),
            (noSource.Kind.ToString(), noSource.Path)
        );
        Assert.True(v9.TryParse(document.ExclusiveGateways[0], out var gateway, out _));
        Assert.Equal("g", gateway.Id);
        Assert.False(v9.TryParse(document.ExclusiveGateways[1], out _, out var noId));
        Assert.Equal("/definitions/process/exclusiveGateway[2]/@id", noId.Path);
    }

    [Theory]
    [InlineData(
        "signing",
        "<altinn:signatureConfig><altinn:signingPdfDataType>pdf</altinn:signingPdfDataType><altinn:signeeProviderId>p</altinn:signeeProviderId><altinn:signeeStatesDataTypeId>states</altinn:signeeStatesDataTypeId></altinn:signatureConfig>",
        "pdf",
        "states",
        null
    )]
    [InlineData(
        "signing",
        "<altinn:signatureConfig><altinn:signeeProviderId /><altinn:signeeStatesDataTypeId>states</altinn:signeeStatesDataTypeId></altinn:signatureConfig>",
        null,
        "states",
        null
    )]
    [InlineData(
        "signing",
        "<altinn:signatureConfig><altinn:signingPdfDataType /><altinn:signeeStatesDataTypeId>states</altinn:signeeStatesDataTypeId></altinn:signatureConfig>",
        null,
        null,
        null
    )]
    [InlineData(
        "payment",
        "<altinn:paymentConfig><altinn:paymentDataType>info</altinn:paymentDataType><altinn:paymentReceiptPdfDataType>receipt</altinn:paymentReceiptPdfDataType></altinn:paymentConfig>",
        null,
        null,
        "receipt"
    )]
    [InlineData(
        "data",
        "<altinn:signatureConfig><altinn:signingPdfDataType>pdf</altinn:signingPdfDataType></altinn:signatureConfig><altinn:paymentConfig><altinn:paymentReceiptPdfDataType>receipt</altinn:paymentReceiptPdfDataType></altinn:paymentConfig>",
        null,
        null,
        null
    )]
    public void V9ReadsTheDataTypesASigningOrPaymentTaskStoresFilesIn(
        string type,
        string configuration,
        string? signingPdf,
        string? signeeStates,
        string? paymentReceipt
    )
    {
        var document = Process(
            $"<bpmn:task id=\"t\"><bpmn:extensionElements><altinn:taskExtension><altinn:taskType>{type}</altinn:taskType>{configuration}</altinn:taskExtension></bpmn:extensionElements></bpmn:task>"
        );

        Assert.True(new V9ProcessParser(document).TryParse(document.Tasks[0], out var task, out _));
        Assert.Equal(
            (signingPdf, signeeStates, paymentReceipt),
            (task.SigningPdfDataType, task.SigneeStatesDataType, task.PaymentReceiptDataType)
        );
    }

    [Theory]
    [InlineData("pdf", "ref-data-as-pdf")]
    [InlineData("subformPdf", "ref-data-as-pdf")]
    [InlineData("eFormidling", null)]
    public void V9ReadsThatAPdfServiceTaskStoresItsPdfsInRefDataAsPdf(string type, string? dataType)
    {
        var document = Process(
            $"<bpmn:serviceTask id=\"t\"><bpmn:extensionElements><altinn:taskExtension><altinn:taskType>{type}</altinn:taskType></altinn:taskExtension></bpmn:extensionElements></bpmn:serviceTask>"
        );

        Assert.True(new V9ProcessParser(document).TryParse(document.Tasks[0], out var task, out _));
        Assert.Equal(dataType, task.PdfDataType);
    }

    private static string EFormidling(string disabled) =>
        "<bpmn:serviceTask id=\"send\"><bpmn:extensionElements><altinn:taskExtension><altinn:taskType>eFormidling</altinn:taskType>"
        + $"<altinn:eFormidlingConfig>{disabled}<altinn:receiver>910075918</altinn:receiver></altinn:eFormidlingConfig>"
        + "</altinn:taskExtension></bpmn:extensionElements></bpmn:serviceTask>";

    [Theory]
    [InlineData("<altinn:disabled>true</altinn:disabled>", true)]
    [InlineData(
        "<altinn:disabled env=\"\"> True </altinn:disabled><altinn:disabled env=\"prod\">true</altinn:disabled>",
        true
    )]
    [InlineData("", false)]
    [InlineData("<altinn:disabled>false</altinn:disabled>", false)]
    [InlineData("<altinn:disabled env=\"local\">true</altinn:disabled>", false)]
    [InlineData("<altinn:disabled>true</altinn:disabled><altinn:disabled env=\"prod\">false</altinn:disabled>", false)]
    [InlineData("<altinn:disabled>true</altinn:disabled><altinn:disabled env=\"prod\"></altinn:disabled>", false)]
    public void V8ReadsWhetherAnEFormidlingTaskIsDisabledInEveryEnvironment(string disabled, bool expected)
    {
        var document = Process(EFormidling(disabled), Typed("other", "data"));
        var v8 = new V8ProcessParser(document);

        Assert.True(v8.TryParse(document.Tasks[0], out var task, out _));
        Assert.Equal(expected, task.DisabledEverywhere);
        Assert.True(v8.TryParse(document.Tasks[1], out var other, out _));
        Assert.False(other.DisabledEverywhere);
    }

    [Fact]
    public void V8ReadsDisabledConfigurationForEFormidlingWrittenInAnotherCase()
    {
        var document = Process(
            "<bpmn:serviceTask id=\"send\"><bpmn:extensionElements><altinn:taskExtension><altinn:taskType>EFormidling</altinn:taskType>"
                + "<altinn:eFormidlingConfig><altinn:disabled>true</altinn:disabled></altinn:eFormidlingConfig>"
                + "</altinn:taskExtension></bpmn:extensionElements></bpmn:serviceTask>"
        );
        var v8 = new V8ProcessParser(document);

        Assert.True(v8.TryParse(document.Tasks[0], out var task, out _));
        Assert.True(task.DisabledEverywhere);
        Assert.True(task.IsTaskType("eFormidling"));
        Assert.False(task.IsTaskType("data"));
        Assert.True(V8ProcessParser.IsTaskType("Feedback", "feedback"));
        Assert.False(V8ProcessParser.IsTaskType(null, "feedback"));
    }

    [Fact]
    public void AnEFormidlingTaskDisabledByNeitherTrueNorFalseIsAProblem()
    {
        var document = Process(EFormidling("<altinn:disabled env=\"tt02\">yes</altinn:disabled>"));

        Assert.False(new V8ProcessParser(document).TryParse(document.Tasks[0], out _, out var problem));
        Assert.Equal(
            (nameof(AppFileProblemKind.WrongType), "/definitions/process/task[1]/eFormidlingConfig/disabled", 4),
            (problem.Kind.ToString(), problem.Path, problem.Range.Start.Line)
        );
    }

    private static string SubformPdf(string config) =>
        "<bpmn:serviceTask id=\"sub\"><bpmn:extensionElements><altinn:taskExtension><altinn:taskType>subformPdf</altinn:taskType>"
        + config
        + "</altinn:taskExtension></bpmn:extensionElements></bpmn:serviceTask>";

    [Fact]
    public void V8AndV9ReadSubformPdfConfig()
    {
        var document = Process(
            SubformPdf(
                "<altinn:subformPdfConfig><altinn:subformComponentId>Sub</altinn:subformComponentId><altinn:subformDataTypeId>Model</altinn:subformDataTypeId></altinn:subformPdfConfig>"
            ),
            SubformPdf(
                "<altinn:subformPdfConfig><altinn:subformUiFolder>subform</altinn:subformUiFolder></altinn:subformPdfConfig>"
            ),
            SubformPdf("")
        );
        var v8 = new V8ProcessParser(document);
        var v9 = new V9ProcessParser(document);

        Assert.True(v8.TryParseSubformPdfConfig(document.Tasks[0], out var firstV8, out _));
        Assert.Equal(("Sub", "Model"), (firstV8?.ComponentId, firstV8?.DataTypeId));
        Assert.True(v9.TryParseSubformPdfConfig(document.Tasks[0], out var firstV9, out _));
        Assert.Null(firstV9);

        Assert.True(v8.TryParseSubformPdfConfig(document.Tasks[1], out var secondV8, out _));
        Assert.Null(secondV8);
        Assert.True(v9.TryParseSubformPdfConfig(document.Tasks[1], out var secondV9, out _));
        Assert.Equal("subform", secondV9);

        Assert.True(v8.TryParseSubformPdfConfig(document.Tasks[2], out var thirdV8, out _));
        Assert.Null(thirdV8);
        Assert.True(v9.TryParseSubformPdfConfig(document.Tasks[2], out var thirdV9, out _));
        Assert.Null(thirdV9);
    }

    [Theory]
    [InlineData(
        "<altinn:subformPdfConfig><altinn:subformDataTypeId>Model</altinn:subformDataTypeId></altinn:subformPdfConfig>",
        nameof(AppFileProblemKind.Missing),
        "/definitions/process/task[1]/subformPdfConfig/subformComponentId"
    )]
    [InlineData(
        "<altinn:subformPdfConfig><altinn:subformComponentId>  </altinn:subformComponentId></altinn:subformPdfConfig>",
        nameof(AppFileProblemKind.WrongType),
        "/definitions/process/task[1]/subformPdfConfig/subformComponentId"
    )]
    [InlineData(
        "<altinn:subformPdfConfig><altinn:subformComponentId>A</altinn:subformComponentId><altinn:subformComponentId>B</altinn:subformComponentId></altinn:subformPdfConfig>",
        nameof(AppFileProblemKind.Repeated),
        "/definitions/process/task[1]/subformPdfConfig/subformComponentId"
    )]
    [InlineData(
        "<altinn:subformPdfConfig><altinn:subformComponentId>A</altinn:subformComponentId><altinn:subformDataTypeId>M1</altinn:subformDataTypeId><altinn:subformDataTypeId>M2</altinn:subformDataTypeId></altinn:subformPdfConfig>",
        nameof(AppFileProblemKind.Repeated),
        "/definitions/process/task[1]/subformPdfConfig/subformDataTypeId"
    )]
    [InlineData(
        "<altinn:subformPdfConfig /><altinn:subformPdfConfig />",
        nameof(AppFileProblemKind.Repeated),
        "/definitions/process/task[1]/subformPdfConfig"
    )]
    public void InvalidV8SubformPdfConfigIsAProblem(string config, string kind, string path)
    {
        var document = Process(SubformPdf(config));

        Assert.False(new V8ProcessParser(document).TryParseSubformPdfConfig(document.Tasks[0], out _, out var problem));
        Assert.Equal((kind, path), (problem.Kind.ToString(), problem.Path));
    }

    [Theory]
    [InlineData(
        "<altinn:subformPdfConfig><altinn:subformUiFolder> </altinn:subformUiFolder></altinn:subformPdfConfig>",
        nameof(AppFileProblemKind.WrongType),
        "/definitions/process/task[1]/subformPdfConfig/subformUiFolder"
    )]
    [InlineData(
        "<altinn:subformPdfConfig><altinn:subformUiFolder>a</altinn:subformUiFolder><altinn:subformUiFolder>b</altinn:subformUiFolder></altinn:subformPdfConfig>",
        nameof(AppFileProblemKind.Repeated),
        "/definitions/process/task[1]/subformPdfConfig/subformUiFolder"
    )]
    public void InvalidV9SubformPdfConfigIsAProblem(string config, string kind, string path)
    {
        var document = Process(SubformPdf(config));

        Assert.False(new V9ProcessParser(document).TryParseSubformPdfConfig(document.Tasks[0], out _, out var problem));
        Assert.Equal((kind, path), (problem.Kind.ToString(), problem.Path));
    }

    [Fact]
    public void WritersReplaceV8SubformPdfConfigWithV9SubformUiFolder()
    {
        var document = Document(
            $"""
            <bpmn:definitions {Namespaces}>
              <bpmn:process id="p">
                <bpmn:serviceTask id="sub" name="sub">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>subformPdf</altinn:taskType>
                      <altinn:subformPdfConfig>
                        <altinn:filenameTextResourceKey>pdf.name</altinn:filenameTextResourceKey>
                        <altinn:subformComponentId>Sub</altinn:subformComponentId>
                        <altinn:subformDataTypeId>Model</altinn:subformDataTypeId>
                      </altinn:subformPdfConfig>
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:serviceTask>
              </bpmn:process>
            </bpmn:definitions>
            """
        );
        var edit = document.Edit();
        var v8 = new V8ProcessWriter(edit);
        var v9 = new V9ProcessWriter(edit);

        Assert.True(v8.RemoveSubformComponentId(document.Tasks[0]));
        Assert.True(v8.RemoveSubformDataTypeId(document.Tasks[0]));
        v9.SetSubformUiFolder(document.Tasks[0], "SubformFolder");

        Assert.Equal(
            $"""
            <bpmn:definitions {Namespaces}>
              <bpmn:process id="p">
                <bpmn:serviceTask id="sub" name="sub">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>subformPdf</altinn:taskType>
                      <altinn:subformPdfConfig>
                        <altinn:filenameTextResourceKey>pdf.name</altinn:filenameTextResourceKey>
                        <altinn:subformUiFolder>SubformFolder</altinn:subformUiFolder>
                      </altinn:subformPdfConfig>
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:serviceTask>
              </bpmn:process>
            </bpmn:definitions>
            """,
            edit.ToContent().Value
        );
    }

    [Fact]
    public void SubformPdfConfigWritersKeepCarriageReturnLineEndings()
    {
        string xml = (
            $"""
                <bpmn:definitions {Namespaces}>
                  <bpmn:process id="p">
                    <bpmn:serviceTask id="sub">
                      <bpmn:extensionElements>
                        <altinn:taskExtension>
                          <altinn:taskType>subformPdf</altinn:taskType>
                          <altinn:subformPdfConfig>
                            <altinn:subformComponentId>Sub</altinn:subformComponentId>
                          </altinn:subformPdfConfig>
                        </altinn:taskExtension>
                      </bpmn:extensionElements>
                    </bpmn:serviceTask>
                  </bpmn:process>
                </bpmn:definitions>
                """ + "\n"
        ).Replace("\n", "\r");
        var document = Document(xml);
        var edit = document.Edit();

        new V8ProcessWriter(edit).RemoveSubformComponentId(document.Tasks[0]);
        new V9ProcessWriter(edit).SetSubformUiFolder(document.Tasks[0], "SubformFolder");

        Assert.Equal(
            xml.Replace(
                "<altinn:subformComponentId>Sub</altinn:subformComponentId>",
                "<altinn:subformUiFolder>SubformFolder</altinn:subformUiFolder>"
            ),
            edit.ToContent().Value
        );
    }

    [Fact]
    public void V9ReadsPaymentDataTypeAutoPdfTaskIdsFlowConditionsAndGatewayDetails()
    {
        var document = Document(
            $"""
            <bpmn:definitions {Namespaces}>
              <bpmn:process id="p">
                <bpmn:task id="Pay_1">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>payment</altinn:taskType>
                      <altinn:paymentConfig>
                        <altinn:paymentDataType>payModel</altinn:paymentDataType>
                      </altinn:paymentConfig>
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:task>
                <bpmn:serviceTask id="PdfTask_1">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>pdf</altinn:taskType>
                      <altinn:autoPdfTaskIds><altinn:taskId>Pay_1</altinn:taskId></altinn:autoPdfTaskIds>
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:serviceTask>
                <bpmn:exclusiveGateway id="Gw_1" default="Flow_default">
                  <bpmn:extensionElements>
                    <altinn:gatewayExtension>
                      <altinn:connectedDataTypeId>model</altinn:connectedDataTypeId>
                    </altinn:gatewayExtension>
                  </bpmn:extensionElements>
                </bpmn:exclusiveGateway>
                <bpmn:sequenceFlow id="Flow_cond" sourceRef="Gw_1" targetRef="End_1">
                  <bpmn:conditionExpression>["equals", ["gatewayAction"], "sign"]</bpmn:conditionExpression>
                </bpmn:sequenceFlow>
                <bpmn:sequenceFlow id="Flow_default" sourceRef="Gw_1" targetRef="End_1" />
                <bpmn:endEvent id="End_1" />
              </bpmn:process>
            </bpmn:definitions>
            """
        );
        var v9 = new V9ProcessParser(document);

        Assert.Equal(6, document.Elements.Count);
        Assert.False(document.HasDiagram);
        Assert.True(v9.TryParse(document.Tasks[0], out var pay, out _));
        Assert.Equal("payModel", pay.PaymentDataType);
        Assert.False(pay.HasAutoPdfTaskIds);
        Assert.True(v9.TryParse(document.Tasks[1], out var pdf, out _));
        Assert.True(pdf.HasAutoPdfTaskIds);
        Assert.True(v9.TryParse(document.ExclusiveGateways[0], out var gw, out _));
        Assert.Equal("Flow_default", gw.DefaultFlowId);
        Assert.Equal("model", gw.ConnectedDataTypeId);
        Assert.True(v9.TryParse(document.SequenceFlows[0], out var cond, out _));
        Assert.Equal("Flow_cond", cond.Id);
        Assert.Equal("""["equals", ["gatewayAction"], "sign"]""", cond.ConditionExpression);
        Assert.True(v9.TryParse(document.SequenceFlows[1], out var def, out _));
        Assert.Null(def.ConditionExpression);
    }

    [Fact]
    public void V9WriterInsertsPdfServiceTaskPinsGatewayAndUpdatesDiagram()
    {
        var document = Document(
            """
            <bpmn:definitions xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:altinn="http://altinn.no/process" xmlns:bpmndi="http://www.omg.org/spec/BPMN/20100524/DI" xmlns:dc="http://www.omg.org/spec/DD/20100524/DC" xmlns:di="http://www.omg.org/spec/DD/20100524/DI">
              <bpmn:process id="p">
                <bpmn:task id="Task_1">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>data</altinn:taskType>
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:task>
                <bpmn:exclusiveGateway id="Gw_1" />
                <bpmn:sequenceFlow id="Flow_1" sourceRef="Task_1" targetRef="Gw_1" />
              </bpmn:process>
              <bpmndi:BPMNDiagram id="Diagram_1">
                <bpmndi:BPMNPlane id="Plane_1" bpmnElement="p">
                  <bpmndi:BPMNShape id="Task_1_di" bpmnElement="Task_1">
                    <dc:Bounds x="100" y="100" width="100" height="80" />
                  </bpmndi:BPMNShape>
                  <bpmndi:BPMNShape id="Gw_1_di" bpmnElement="Gw_1">
                    <dc:Bounds x="300" y="115" width="50" height="50" />
                  </bpmndi:BPMNShape>
                  <bpmndi:BPMNEdge id="Flow_1_di" bpmnElement="Flow_1">
                    <di:waypoint x="200" y="140" />
                    <di:waypoint x="300" y="140" />
                  </bpmndi:BPMNEdge>
                </bpmndi:BPMNPlane>
              </bpmndi:BPMNDiagram>
            </bpmn:definitions>
            """
        );
        Assert.True(document.HasDiagram);
        var edit = document.Edit();
        var writer = new V9ProcessWriter(edit);

        writer.InsertServiceTask(
            document.SequenceFlows[0],
            document.Elements[0],
            "PdfTask_Task_1",
            "Lag PDF",
            "Flow_PdfTask_Task_1_to_Gw_1",
            new V9ServiceTaskConfig.Pdf("Task_1")
        );
        writer.SetGatewayConnectedDataType(document.ExclusiveGateways[0], "model");
        Assert.True(
            writer.TryAddDiagramTaskAndEdge("Task_1", "PdfTask_Task_1", "Flow_1", "Flow_PdfTask_Task_1_to_Gw_1", "Gw_1")
        );

        var updated = Document(edit.ToContent().Value);
        var v9 = new V9ProcessParser(updated);
        Assert.Equal(2, updated.Tasks.Count);
        Assert.True(v9.TryParse(updated.Tasks[1], out var pdfTask, out _));
        Assert.Equal("PdfTask_Task_1", pdfTask.Id);
        Assert.Equal(ProcessTaskElement.ServiceTask, pdfTask.Element);
        Assert.Equal("pdf", pdfTask.TaskType);
        Assert.True(pdfTask.HasAutoPdfTaskIds);
        Assert.True(v9.HasTaskExtension(updated.Tasks[1], new V9ServiceTaskConfig.Pdf("Task_1")));
        Assert.False(v9.HasTaskExtension(updated.Tasks[1], new V9ServiceTaskConfig.Pdf(null)));
        Assert.True(v9.TryParse(updated.ExclusiveGateways[0], out var gw, out _));
        Assert.Equal("model", gw.ConnectedDataTypeId);
        Assert.Equal(2, updated.SequenceFlows.Count);
        Assert.True(v9.TryParse(updated.SequenceFlows[0], out var f1, out _));
        Assert.Equal(("Task_1", "PdfTask_Task_1"), (f1.Source, f1.Target));
        Assert.True(v9.TryParse(updated.SequenceFlows[1], out var f2, out _));
        Assert.Equal(("PdfTask_Task_1", "Gw_1"), (f2.Source, f2.Target));
        Assert.Contains("PdfTask_Task_1_di", updated.Content.Value, StringComparison.Ordinal);
        Assert.Contains("Flow_PdfTask_Task_1_to_Gw_1_di", updated.Content.Value, StringComparison.Ordinal);
    }

    [Fact]
    public void V9WriterInsertsEFormidlingServiceTaskAndParserMatchesItsExtension()
    {
        var document = Document(
            $"""
            <bpmn:definitions {Namespaces}>
              <bpmn:process id="p">
                <bpmn:task id="Task_1">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>data</altinn:taskType>
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:task>
                <bpmn:endEvent id="End_1">
                  <bpmn:incoming>Flow_1</bpmn:incoming>
                </bpmn:endEvent>
                <bpmn:sequenceFlow id="Flow_1" sourceRef="Task_1" targetRef="End_1" />
              </bpmn:process>
            </bpmn:definitions>
            """
        );
        var config = new V9ServiceTaskConfig.EFormidling(
            new V9EFormidlingConfig(
                DisabledEverywhere: false,
                DisabledEnvironments: ["development", "production"],
                Receiver: "910075918",
                Process: "urn:no:difi:profile:arkivmelding:administrasjon:ver1.0",
                Standard: "urn:no:difi:arkivmelding:xsd::arkivmelding",
                TypeVersion: "2.0",
                Type: "arkivmelding",
                SecurityLevel: "3",
                DpfShipmentType: "altinn3",
                DataTypes: ["model", "attachment"]
            )
        );
        var edit = document.Edit();
        new V9ProcessWriter(edit).InsertServiceTask(
            document.SequenceFlows[0],
            document.Elements[0],
            "EFormidlingTask_Task_1",
            "Send med eFormidling",
            "Flow_EFormidlingTask_Task_1_to_End_1",
            config
        );

        var updated = Document(edit.ToContent().Value);
        var v9 = new V9ProcessParser(updated);
        Assert.Equal(2, updated.Tasks.Count);
        Assert.True(v9.TryParse(updated.Tasks[1], out var task, out _));
        Assert.Equal(("EFormidlingTask_Task_1", "eFormidling"), (task.Id, task.TaskType));
        Assert.Equal(ProcessTaskElement.ServiceTask, task.Element);
        Assert.True(v9.HasTaskExtension(updated.Tasks[1], config));
        Assert.False(
            v9.HasTaskExtension(
                updated.Tasks[1],
                new V9ServiceTaskConfig.EFormidling(config.Configuration with { DisabledEverywhere = true })
            )
        );
        Assert.Contains("<altinn:disabled env=\"development\">true</altinn:disabled>", updated.Content.Value);
        Assert.Contains("<altinn:disabled env=\"production\">true</altinn:disabled>", updated.Content.Value);
        Assert.Contains("<altinn:dataType>attachment</altinn:dataType>", updated.Content.Value);
        Assert.Contains("<bpmn:incoming>Flow_EFormidlingTask_Task_1_to_End_1</bpmn:incoming>", updated.Content.Value);
    }

    private static string WithGatewayBeforeEnd(bool diagramHasLastEdge = true)
    {
        var lastEdge = diagramHasLastEdge
            ? "\n      <bpmndi:BPMNEdge id=\"F3_di\" bpmnElement=\"F3\"><di:waypoint x=\"350\" y=\"140\" /><di:waypoint x=\"380\" y=\"140\" /><di:waypoint x=\"380\" y=\"200\" /></bpmndi:BPMNEdge>"
            : "";
        return $"""
            <bpmn:definitions xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:altinn="http://altinn.no/process" xmlns:bpmndi="http://www.omg.org/spec/BPMN/20100524/DI" xmlns:dc="http://www.omg.org/spec/DD/20100524/DC" xmlns:di="http://www.omg.org/spec/DD/20100524/DI">
              <bpmn:process id="p">
                <bpmn:task id="Task_1">
                  <bpmn:incoming>F2</bpmn:incoming>
                  <bpmn:outgoing>F1</bpmn:outgoing>
                </bpmn:task>
                <bpmn:exclusiveGateway id="Gw_1">
                  <bpmn:incoming>F1</bpmn:incoming>
                  <bpmn:outgoing>F2</bpmn:outgoing>
                  <bpmn:outgoing>F3</bpmn:outgoing>
                </bpmn:exclusiveGateway>
                <bpmn:endEvent id="End_1">
                  <bpmn:incoming>F3</bpmn:incoming>
                </bpmn:endEvent>
                <bpmn:sequenceFlow id="F1" sourceRef="Task_1" targetRef="Gw_1" />
                <bpmn:sequenceFlow id="F2" sourceRef="Gw_1" targetRef="Task_1" />
                <bpmn:sequenceFlow id="F3" sourceRef="Gw_1" targetRef="End_1" />
              </bpmn:process>
              <bpmndi:BPMNDiagram id="Diagram_1">
                <bpmndi:BPMNPlane id="Plane_1" bpmnElement="p">
                  <bpmndi:BPMNShape id="Gw_1_di" bpmnElement="Gw_1"><dc:Bounds x="300" y="115" width="50" height="50" /></bpmndi:BPMNShape>
                  <bpmndi:BPMNEdge id="F1_di" bpmnElement="F1"><di:waypoint x="200" y="140" /><di:waypoint x="300" y="140" /></bpmndi:BPMNEdge>{lastEdge}
                </bpmndi:BPMNPlane>
              </bpmndi:BPMNDiagram>
            </bpmn:definitions>
            """;
    }

    [Theory]
    [InlineData(
        true,
        """<di:waypoint x="200" y="140" /><di:waypoint x="380" y="140" /><di:waypoint x="380" y="200" />"""
    )]
    // Without all the edges there is no line to join, and the flow keeps the one it had.
    [InlineData(false, """<di:waypoint x="200" y="140" /><di:waypoint x="300" y="140" />""")]
    public void V9WriterLeadsAFlowPastAnElementAndRemovesIt(bool diagramHasLastEdge, string waypoints)
    {
        var document = Document(WithGatewayBeforeEnd(diagramHasLastEdge));
        var edit = document.Edit();
        var writer = new V9ProcessWriter(edit);

        writer.LeadPast(document.SequenceFlows[0], [document.SequenceFlows[2]]);
        writer.Remove([.. document.Elements.Where(element => element.Id is "Gw_1" or "F2" or "F3")]);

        Assert.Equal(
            $"""
            <bpmn:definitions xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:altinn="http://altinn.no/process" xmlns:bpmndi="http://www.omg.org/spec/BPMN/20100524/DI" xmlns:dc="http://www.omg.org/spec/DD/20100524/DC" xmlns:di="http://www.omg.org/spec/DD/20100524/DI">
              <bpmn:process id="p">
                <bpmn:task id="Task_1">
                  <bpmn:outgoing>F1</bpmn:outgoing>
                </bpmn:task>
                <bpmn:endEvent id="End_1">
                  <bpmn:incoming>F1</bpmn:incoming>
                </bpmn:endEvent>
                <bpmn:sequenceFlow id="F1" sourceRef="Task_1" targetRef="End_1" />
              </bpmn:process>
              <bpmndi:BPMNDiagram id="Diagram_1">
                <bpmndi:BPMNPlane id="Plane_1" bpmnElement="p">
                  <bpmndi:BPMNEdge id="F1_di" bpmnElement="F1">{waypoints}</bpmndi:BPMNEdge>
                </bpmndi:BPMNPlane>
              </bpmndi:BPMNDiagram>
            </bpmn:definitions>
            """,
            edit.ToContent().Value
        );
    }

    [Fact]
    public void AWriterRefusesFlowsAndElementsOfAnotherDocument()
    {
        var document = Document(WithGatewayBeforeEnd());
        var other = Document(WithGatewayBeforeEnd());
        var writer = new V9ProcessWriter(document.Edit());

        Assert.Throws<ArgumentException>(() => writer.LeadPast(document.SequenceFlows[0], [other.SequenceFlows[2]]));
        Assert.Throws<ArgumentException>(() => writer.LeadPast(document.SequenceFlows[0], []));
        Assert.Throws<ArgumentException>(() => writer.Remove([other.Elements[1]]));
    }

    [Theory]
    [InlineData("""<bpmn:association id="a" sourceRef="Task_1" targetRef="Note" />""", true)]
    [InlineData("""<bpmn:boundaryEvent id="b" attachedToRef="Task_1" />""", true)]
    [InlineData(
        """<bpmn:task id="t"><bpmn:extensionElements><altinn:taskId> Task_1 </altinn:taskId></bpmn:extensionElements></bpmn:task>""",
        true
    )]
    [InlineData("""<bpmn:sequenceFlow id="f" sourceRef="Task_1" targetRef="End_1" />""", false)]
    [InlineData("""<bpmn:endEvent id="e"><bpmn:incoming>Task_1</bpmn:incoming></bpmn:endEvent>""", false)]
    [InlineData(
        """<bpmn:task id="Task_1" name="x"><bpmn:documentation>Task_1</bpmn:documentation></bpmn:task>""",
        false
    )]
    [InlineData("""<bpmn:task id="Task_11"><bpmn:documentation>About Task_1</bpmn:documentation></bpmn:task>""", false)]
    public void ADocumentSaysWhetherSomethingBesideTheFlowsNamesAnElement(string element, bool expected) =>
        Assert.Equal(expected, Process(element).NamesBesideFlows(["Task_1"]));

    [Fact]
    public void V7FollowsAnIncomingFlowAndV8WritesTheGatewayDefaultAndCondition()
    {
        var document = Process(
            """<bpmn:task id="t"><bpmn:extensionElements><altinn:taskExtension/></bpmn:extensionElements></bpmn:task>""",
            """<bpmn:sequenceFlow id="in" sourceRef="t" targetRef="g"/>""",
            """<bpmn:exclusiveGateway id="g"><bpmn:incoming>in</bpmn:incoming></bpmn:exclusiveGateway>""",
            """<bpmn:sequenceFlow xmlns:a="http://altinn.no" id="out" sourceRef="g" targetRef="end" a:flowtype="back"/>"""
        );
        var v7 = new V7ProcessParser(document);
        var flow = document.SequenceFlows[1];
        Assert.True(v7.TryParse(flow, out var parsed, out _));
        Assert.Equal(("out", "g", "back"), (parsed.Id, parsed.Source, parsed.FlowType));
        Assert.True(v7.TryFindSourceTask(flow, out var task, out var gateway));
        Assert.Same(document.Tasks[0], task);
        Assert.NotNull(gateway);
        var edit = document.Edit();
        new V7ProcessWriter(edit).RemoveFlowType(flow);
        var writer = new V8ProcessWriter(edit);
        Assert.True(writer.TrySetDefault(gateway, parsed.Id));
        writer.SetTaskExtension(task, "confirmation", "confirm", "reject", "reject");
        writer.SetCondition(flow, "a < b");
        var text = edit.ToContent().Value;
        Assert.DoesNotContain("flowtype", text);
        Assert.Contains("default=\"out\"", text);
        Assert.Contains("<bpmn:conditionExpression>a &lt; b</bpmn:conditionExpression>", text);
        Assert.Contains(
            "<altinn:actions><altinn:action>confirm</altinn:action><altinn:action>reject</altinn:action></altinn:actions>",
            text
        );
        var after = Document(text);
        Assert.True(new V8ProcessParser(after).TryParse(after.Tasks[0], out var result, out _));
        Assert.Equal("confirmation", result.TaskType);
    }

    private static string Signing(string id, string extension) =>
        $"<bpmn:task id=\"{id}\">\n      <bpmn:extensionElements>\n        <altinn:taskExtension>\n          <altinn:taskType>signing</altinn:taskType>\n{extension}        </altinn:taskExtension>\n      </bpmn:extensionElements>\n    </bpmn:task>";

    [Fact]
    public void TheSignatureConfigurationAndTheActionsOfATaskAreReadAsTheAppReadsThem()
    {
        var document = Process(
            Signing(
                "Task_1",
                "          <altinn:actions><altinn:action>sign</altinn:action><altinn:action>reject</altinn:action></altinn:actions>\n"
                    + "          <altinn:signatureConfig><altinn:signatureDataType>signatures</altinn:signatureDataType><altinn:signeeStatesDataTypeId>states</altinn:signeeStatesDataTypeId><altinn:signeeProviderId>provider</altinn:signeeProviderId><altinn:runDefaultValidator>true</altinn:runDefaultValidator></altinn:signatureConfig>\n"
            ),
            Signing(
                "Task_2",
                "          <altinn:signatureConfig><altinn:signatureDataType></altinn:signatureDataType><altinn:signeeProviderId /></altinn:signatureConfig>\n"
            ),
            Signing("Task_3", ""),
            Signing(
                "Task_4",
                "          <altinn:signatureConfig><altinn:runDefaultValidator>yes</altinn:runDefaultValidator></altinn:signatureConfig>\n"
            ),
            Signing(
                "Task_5",
                "          <altinn:signatureConfig><altinn:signatureDataType>a</altinn:signatureDataType><altinn:signatureDataType>b</altinn:signatureDataType></altinn:signatureConfig>\n"
            )
        );
        var parser = new V9ProcessParser(document);

        Assert.True(parser.TryParseSignatureConfig(document.Tasks[0], out var full, out _));
        Assert.NotNull(full);
        Assert.Equal(
            ("signatures", "states", true, true, true),
            (
                full.SignatureDataType,
                full.SigneeStatesDataType,
                full.HasSigneeProvider,
                full.RunDefaultValidator,
                full.WritesRunDefaultValidator
            )
        );
        Assert.Equal(["sign", "reject"], parser.Actions(document.Tasks[0]));

        // An empty element names nothing, and the validator does not run where it is not written.
        Assert.True(parser.TryParseSignatureConfig(document.Tasks[1], out var empty, out _));
        Assert.NotNull(empty);
        Assert.Equal(
            (null, null, false, false, false),
            (
                empty.SignatureDataType,
                empty.SigneeStatesDataType,
                empty.HasSigneeProvider,
                empty.RunDefaultValidator,
                empty.WritesRunDefaultValidator
            )
        );
        Assert.Empty(parser.Actions(document.Tasks[1]));

        Assert.True(parser.TryParseSignatureConfig(document.Tasks[2], out var none, out _));
        Assert.Null(none);
        Assert.False(parser.TryParseSignatureConfig(document.Tasks[3], out _, out var notBoolean));
        Assert.Equal(AppFileProblemKind.WrongType, notBoolean.Kind);
        Assert.False(parser.TryParseSignatureConfig(document.Tasks[4], out _, out var repeated));
        Assert.Equal(AppFileProblemKind.Repeated, repeated.Kind);
    }

    [Fact]
    public void TheSigningValidatorIsTurnedOnAndTheSignatureDataTypeNamedWithEverythingElseAsItIs()
    {
        const string before =
            "          <altinn:signatureConfig>\n            <altinn:signatureDataType><![CDATA[signatures]]></altinn:signatureDataType>\n            <!-- </altinn:signatureConfig> -->\n          </altinn:signatureConfig>\n";
        const string written =
            "          <altinn:signatureConfig>\n            <altinn:signatureDataType>a&lt;b</altinn:signatureDataType>\n            <!-- </altinn:signatureConfig> -->\n            <altinn:runDefaultValidator>true</altinn:runDefaultValidator>\n          </altinn:signatureConfig>\n";
        const string off =
            "          <altinn:signatureConfig><altinn:signatureDataType>s</altinn:signatureDataType><altinn:runDefaultValidator>false</altinn:runDefaultValidator></altinn:signatureConfig>\n";
        var document = Process(Signing("Task_1", before), Signing("Task_2", off), Signing("Task_3", ""));
        var edit = document.Edit();
        var writer = new V9ProcessWriter(edit);

        writer.SetSignatureDataType(document.Tasks[0], "a<b");
        writer.SetRunDefaultValidator(document.Tasks[0]);
        writer.SetRunDefaultValidator(document.Tasks[1]);

        Assert.Equal(
            Process(
                Signing("Task_1", written),
                Signing("Task_2", off.Replace(">false<", ">true<")),
                Signing("Task_3", "")
            ).Content.Value,
            edit.ToContent().Value
        );
        Assert.Throws<InvalidOperationException>(() => writer.SetRunDefaultValidator(document.Tasks[2]));
        Assert.Throws<InvalidOperationException>(() => writer.SetSignatureDataType(document.Tasks[2], "a"));
    }

    [Fact]
    public void TheValuesOfTheAltinnExtensionElementsAreGivenWhereverTheyAreWritten()
    {
        var document = Process(
            Signing(
                "Task_1",
                "          <altinn:actions><altinn:action> sign </altinn:action></altinn:actions>\n"
                    + "          <altinn:signatureConfig><altinn:signatureDataType><![CDATA[signatures]]></altinn:signatureDataType><altinn:dataTypesToSign><altinn:dataType>model</altinn:dataType></altinn:dataTypesToSign><altinn:signeeProviderId /></altinn:signatureConfig>\n"
            ),
            "<bpmn:exclusiveGateway id=\"Gw\"><bpmn:extensionElements><altinn:connectedDataTypeId>model-2</altinn:connectedDataTypeId></bpmn:extensionElements><bpmn:outgoing>Flow_1</bpmn:outgoing></bpmn:exclusiveGateway>"
        );

        Assert.Equal(["signing", "sign", "signatures", "model", "model-2"], document.ExtensionValues());
    }
}
