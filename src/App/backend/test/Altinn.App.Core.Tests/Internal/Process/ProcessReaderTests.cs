using Altinn.App.Core.Constants;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Internal.Process.Elements.Base;
using Altinn.App.Core.Tests.Internal.Process.TestUtils;

namespace Altinn.App.Core.Tests.Internal.Process;

public class ProcessReaderTests
{
    [Fact]
    public void TestBpmnRead()
    {
        ProcessReader pr = ProcessTestUtils.SetupProcessReader("simple-gateway.bpmn");
        Assert.Equal(["StartEvent"], pr.GetStartEventIds());
        Assert.Equal(["Task1", "Task2"], pr.GetProcessTaskIds());
        Assert.Equal(["EndEvent"], pr.GetEndEventIds());
        Assert.Equal(["Flow1", "Flow2", "Flow3", "Flow4", "Flow5"], pr.GetSequenceFlowIds());
        Assert.Equal(["Gateway1"], pr.GetExclusiveGatewayIds());
    }

    [Fact]
    public async Task IsStartEvent_returns_true_when_element_is_StartEvent()
    {
        TelemetrySink telemetrySink = new();
        IProcessReader pr = ProcessTestUtils.SetupProcessReader("simple-gateway.bpmn", null, telemetrySink);
        Assert.True(pr.IsStartEvent("StartEvent"));

        await Verify(telemetrySink.GetSnapshot());
    }

    [Fact]
    public void IsStartEvent_returns_false_when_element_is_not_StartEvent()
    {
        IProcessReader pr = ProcessTestUtils.SetupProcessReader("simple-gateway.bpmn");
        Assert.False(pr.IsStartEvent("Task1"));
        Assert.False(pr.IsStartEvent("EndEvent"));
        Assert.False(pr.IsStartEvent("Gateway1"));
        Assert.False(pr.IsStartEvent("Foobar"));
        Assert.False(pr.IsStartEvent(null));
    }

    [Fact]
    public void IsProcessTask_returns_true_when_element_is_ProcessTask()
    {
        IProcessReader pr = ProcessTestUtils.SetupProcessReader("simple-gateway.bpmn");
        Assert.True(pr.IsProcessTask("Task1"));
    }

    [Fact]
    public void IsProcessTask_returns_false_when_element_is_not_ProcessTask()
    {
        IProcessReader pr = ProcessTestUtils.SetupProcessReader("simple-gateway.bpmn");
        Assert.False(pr.IsProcessTask("StartEvent"));
        Assert.False(pr.IsProcessTask("EndEvent"));
        Assert.False(pr.IsProcessTask("Gateway1"));
        Assert.False(pr.IsProcessTask("Foobar"));
        Assert.False(pr.IsProcessTask(null));
    }

    [Fact]
    public void IsEndEvent_returns_true_when_element_is_EndEvent()
    {
        IProcessReader pr = ProcessTestUtils.SetupProcessReader("simple-gateway.bpmn");
        Assert.True(pr.IsEndEvent("EndEvent"));
    }

    [Fact]
    public void IsEndEvent_returns_false_when_element_is_not_EndEvent()
    {
        IProcessReader pr = ProcessTestUtils.SetupProcessReader("simple-gateway.bpmn");
        Assert.False(pr.IsEndEvent("StartEvent"));
        Assert.False(pr.IsEndEvent("Task1"));
        Assert.False(pr.IsEndEvent("Gateway1"));
        Assert.False(pr.IsEndEvent("Foobar"));
        Assert.False(pr.IsEndEvent(null));
    }

    [Fact]
    public void GetNextElement_returns_gateway()
    {
        var currentElement = "Task1";
        ProcessReader pr = ProcessTestUtils.SetupProcessReader("simple-gateway.bpmn");
        List<ProcessElement> nextElements = pr.GetNextElements(currentElement);
        Assert.Equivalent(
            ProcessElementMembers(
                new List<ProcessElement>()
                {
                    new ExclusiveGateway()
                    {
                        Id = "Gateway1",
                        Incoming = new List<string>() { "Flow2" },
                        Outgoing = new List<string>() { "Flow3", "Flow4" },
                    },
                }
            ),
            ProcessElementMembers(nextElements),
            strict: true
        );
    }

    [Fact]
    public void GetNextElement_returns_task()
    {
        var bpmnfile = "simple-linear.bpmn";
        var currentElement = "Task1";
        ProcessReader pr = ProcessTestUtils.SetupProcessReader(bpmnfile);
        List<ProcessElement> nextElements = pr.GetNextElements(currentElement);
        Assert.Equivalent(
            ProcessElementMembers(
                new List<ProcessElement>
                {
                    new ProcessTask()
                    {
                        Id = "Task2",
                        Incoming = new List<string> { "Flow2" },
                        Outgoing = new List<string> { "Flow3" },
                        Name = "Bekreft skjemadata",
                    },
                }
            ),
            ProcessElementMembers(nextElements),
            strict: true
        );
    }

    [Fact]
    public void GetNextElement_returns_all_targets_after_gateway()
    {
        var bpmnfile = "simple-gateway.bpmn";
        var currentElement = "Gateway1";
        ProcessReader pr = ProcessTestUtils.SetupProcessReader(bpmnfile);
        List<ProcessElement> nextElements = pr.GetNextElements(currentElement);
        Assert.Equivalent(
            ProcessElementMembers(
                new List<ProcessElement>
                {
                    new ProcessTask()
                    {
                        Id = "Task2",
                        Incoming = new List<string>() { "Flow3" },
                        Outgoing = new List<string>() { "Flow5" },
                    },
                    new EndEvent()
                    {
                        Id = "EndEvent",
                        Incoming = new List<string>() { "Flow4", "Flow5" },
                        Outgoing = new List<string>(),
                    },
                }
            ),
            ProcessElementMembers(nextElements),
            strict: true
        );
    }

    [Fact]
    public void GetNextElement_returns_task1_in_simple_process()
    {
        var bpmnfile = "simple-linear.bpmn";
        var currentElement = "StartEvent";
        ProcessReader pr = ProcessTestUtils.SetupProcessReader(bpmnfile);
        List<ProcessElement> nextElements = pr.GetNextElements(currentElement);
        Assert.Equivalent(
            ProcessElementMembers(
                new List<ProcessElement>()
                {
                    new ProcessTask()
                    {
                        Id = "Task1",
                        Name = "Utfylling",
                        Incoming = new List<string>() { "Flow1" },
                        Outgoing = new List<string>() { "Flow2" },
                    },
                }
            ),
            ProcessElementMembers(nextElements),
            strict: true
        );
    }

    [Fact]
    public void GetNextElement_returns_task2_in_simple_process()
    {
        var bpmnfile = "simple-linear.bpmn";
        var currentElement = "Task1";
        ProcessReader pr = ProcessTestUtils.SetupProcessReader(bpmnfile);
        List<ProcessElement> nextElements = pr.GetNextElements(currentElement);
        Assert.Equivalent(
            ProcessElementMembers(
                new List<ProcessElement>()
                {
                    new ProcessTask()
                    {
                        Id = "Task2",
                        Name = "Bekreft skjemadata",
                        Incoming = new List<string>() { "Flow2" },
                        Outgoing = new List<string>() { "Flow3" },
                    },
                }
            ),
            ProcessElementMembers(nextElements),
            strict: true
        );
    }

    [Fact]
    public void GetNextElement_returns_endevent_in_simple_process()
    {
        var bpmnfile = "simple-linear.bpmn";
        var currentElement = "Task2";
        ProcessReader pr = ProcessTestUtils.SetupProcessReader(bpmnfile);
        List<ProcessElement> nextElements = pr.GetNextElements(currentElement);
        Assert.Equivalent(
            ProcessElementMembers(
                new List<ProcessElement>()
                {
                    new EndEvent()
                    {
                        Id = "EndEvent",
                        Incoming = new List<string>() { "Flow3" },
                        Outgoing = new List<string>(),
                    },
                }
            ),
            ProcessElementMembers(nextElements),
            strict: true
        );
    }

    [Fact]
    public void GetNextElement_returns_emptylist_if_task_without_output()
    {
        var bpmnfile = "simple-no-end.bpmn";
        var currentElement = "Task2";
        ProcessReader pr = ProcessTestUtils.SetupProcessReader(bpmnfile);
        List<ProcessElement> nextElements = pr.GetNextElements(currentElement);
        Assert.Empty(nextElements);
    }

    [Fact]
    public void GetNextElement_currentElement_null()
    {
        var bpmnfile = "simple-linear.bpmn";
        ProcessReader pr = ProcessTestUtils.SetupProcessReader(bpmnfile);
        Assert.ThrowsAny<ArgumentNullException>(() => pr.GetNextElements(null!));
    }

    [Fact]
    public void GetNextElement_throws_exception_if_step_not_found()
    {
        var bpmnfile = "simple-linear.bpmn";
        var currentElement = "NoStep";
        ProcessReader pr = ProcessTestUtils.SetupProcessReader(bpmnfile);
        Assert.ThrowsAny<ProcessException>(() => pr.GetNextElements(currentElement));
    }

    [Fact]
    public void GetOutgoingSequenceFlows_returns_empty_list_if_input_is_null()
    {
        var bpmnfile = "simple-gateway-default.bpmn";
        ProcessReader pr = ProcessTestUtils.SetupProcessReader(bpmnfile);
        Assert.Empty(pr.GetOutgoingSequenceFlows(null));
    }

    [Fact]
    public void GetOutgoingSequenceFlows_returns_SequenceFlow_objects_for_outgoing_flows_from_ProcessTask()
    {
        var bpmnfile = "simple-gateway-default.bpmn";
        ProcessReader pr = ProcessTestUtils.SetupProcessReader(bpmnfile);
        List<SequenceFlow> outgoingFLows = pr.GetOutgoingSequenceFlows(pr.GetFlowElement("Task1"));
        Assert.Equivalent(
            new List<SequenceFlow>
            {
                new SequenceFlow()
                {
                    Id = "Flow2",
                    FlowType = null!,
                    SourceRef = "Task1",
                    TargetRef = "Gateway1",
                },
            },
            outgoingFLows,
            strict: true
        );
    }

    [Fact]
    public void GetOutgoingSequenceFlows_returns_SequenceFlow_objects_for_outgoing_flows_from_Gateway()
    {
        var bpmnfile = "simple-gateway-default.bpmn";
        ProcessReader pr = ProcessTestUtils.SetupProcessReader(bpmnfile);
        List<SequenceFlow> outgoingFLows = pr.GetOutgoingSequenceFlows(pr.GetFlowElement("Gateway1"));
        Assert.Equivalent(
            new List<SequenceFlow>
            {
                new SequenceFlow()
                {
                    Id = "Flow3",
                    FlowType = null!,
                    SourceRef = "Gateway1",
                    TargetRef = "Task2",
                },
                new SequenceFlow()
                {
                    Id = "Flow4",
                    FlowType = null!,
                    SourceRef = "Gateway1",
                    TargetRef = "EndEvent",
                },
            },
            outgoingFLows,
            strict: true
        );
    }

    [Fact]
    public void GetOutgoingSequenceFlows_returns_empty_list_when_no_outgoing()
    {
        var bpmnfile = "simple-gateway-default.bpmn";
        ProcessReader pr = ProcessTestUtils.SetupProcessReader(bpmnfile);
        List<SequenceFlow> outgoingFLows = pr.GetOutgoingSequenceFlows(pr.GetFlowElement("EndEvent"));
        Assert.Empty(outgoingFLows);
    }

    [Fact]
    public void Constructor_Fails_if_invalid_bpmn()
    {
        Assert.Throws<InvalidOperationException>(() => ProcessTestUtils.SetupProcessReader("not-bpmn.bpmn"));
    }

    [Fact]
    public void GetFlowElement_returns_StartEvent_with_id()
    {
        var bpmnfile = "simple-gateway-default.bpmn";
        ProcessReader pr = ProcessTestUtils.SetupProcessReader(bpmnfile);
        Assert.Equivalent(
            new StartEvent()
            {
                Id = "StartEvent",
                Name = null!,
                Incoming = new List<string>(),
                Outgoing = new List<string> { "Flow1" },
            },
            Assert.IsType<StartEvent>(pr.GetFlowElement("StartEvent")),
            strict: true
        );
    }

    [Fact]
    public void GetFlowElement_returns_ProcessTask_with_id()
    {
        var bpmnfile = "simple-gateway-default.bpmn";
        ProcessReader pr = ProcessTestUtils.SetupProcessReader(bpmnfile);
        Assert.Equivalent(
            new ProcessTask()
            {
                Id = "Task1",
                Name = null!,
                Incoming = new List<string> { "Flow1" },
                Outgoing = new List<string> { "Flow2" },
                ExtensionElements = new ExtensionElements()
                {
                    TaskExtension = new AltinnTaskExtension()
                    {
                        AltinnActions = new List<AltinnAction>()
                        {
                            new("submit", ActionType.ProcessAction),
                            new("lookup", ActionType.ServerAction),
                        },
                        TaskType = AltinnTaskTypes.Data,
                        SignatureConfiguration = new()
                        {
                            DataTypesToSign = new() { "default", "default2" },
                            SignatureDataType = "signature",
                            UniqueFromSignaturesInDataTypes = new() { "signature1" },
                        },
                    },
                },
            },
            Assert.IsType<ProcessTask>(pr.GetFlowElement("Task1")),
            strict: true
        );
    }

    [Fact]
    public void GetFlowElement_returns_EndEvent_with_id()
    {
        var bpmnfile = "simple-gateway-default.bpmn";
        ProcessReader pr = ProcessTestUtils.SetupProcessReader(bpmnfile);
        Assert.Equivalent(
            new EndEvent()
            {
                Id = "EndEvent",
                Name = null!,
                Incoming = new List<string> { "Flow4", "Flow5" },
                Outgoing = new List<string>(),
            },
            Assert.IsType<EndEvent>(pr.GetFlowElement("EndEvent")),
            strict: true
        );
    }

    [Fact]
    public void GetFlowElement_returns_null_when_id_not_found()
    {
        var bpmnfile = "simple-gateway-default.bpmn";
        ProcessReader pr = ProcessTestUtils.SetupProcessReader(bpmnfile);
        Assert.Null(pr.GetFlowElement("Foobar"));
    }

    [Fact]
    public void GetFlowElement_returns_Gateway_with_id()
    {
        var bpmnfile = "simple-gateway-default.bpmn";
        ProcessReader pr = ProcessTestUtils.SetupProcessReader(bpmnfile);
        Assert.Equivalent(
            new ExclusiveGateway()
            {
                Id = "Gateway1",
                Name = null!,
                Default = "Flow3",
                Incoming = new List<string> { "Flow2" },
                Outgoing = new List<string> { "Flow3", "Flow4" },
            },
            Assert.IsType<ExclusiveGateway>(pr.GetFlowElement("Gateway1")),
            strict: true
        );
    }

    [Fact]
    public void SignatureConfiguration_WorksAsExpected()
    {
        var bpmnfile = "simple-gateway-signature-config.bpmn";
        ProcessReader pr = ProcessTestUtils.SetupProcessReader(bpmnfile);

        var task1 = (ProcessTask)pr.GetFlowElement("Task1")!;
        Assert.Equivalent(
            new AltinnSignatureConfiguration
            {
                DataTypesToSign = ["signatureDataType1", "signatureDataType2"],
                SignatureDataType = "signature",
                UniqueFromSignaturesInDataTypes = ["signature1"],
                SigneeProviderId = "signeeProviderId",
                SigneeStatesDataTypeId = "signeeStatesDataTypeId",
                CorrespondenceResources =
                [
                    new AltinnEnvironmentConfig { Environment = null, Value = "correspondenceResource" },
                    new AltinnEnvironmentConfig { Environment = "tt02", Value = "correspondenceResourceTt02" },
                    new AltinnEnvironmentConfig { Environment = "prod", Value = "correspondenceResourceProd" },
                ],
            },
            task1.ExtensionElements!.TaskExtension!.SignatureConfiguration,
            strict: true
        );
    }

    [Fact]
    public void PdfConfiguration_ReadsAutoPdfTaskIds()
    {
        var bpmnfile = "pdf-service-task.bpmn";
        ProcessReader pr = ProcessTestUtils.SetupProcessReader(bpmnfile);

        var taskExtension = pr.GetAltinnTaskExtension("Task_Pdf");

        Assert.Equal(["Task_1", "Task_2"], taskExtension!.PdfConfiguration!.AutoPdfTaskIds);
    }

    // The expected elements are declared as ProcessElement, so only its members are compared
    private static List<object> ProcessElementMembers(IEnumerable<ProcessElement> elements) =>
        elements
            .Select(e =>
                (object)
                    new
                    {
                        e.Id,
                        e.Name,
                        e.Incoming,
                        e.Outgoing,
                    }
            )
            .ToList();
}
