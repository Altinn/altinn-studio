using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements;

namespace Altinn.App.PlatformServices.Tests.Helpers;

public class ProcessHelperTests
{
    [Fact]
    public void GetValidStartEventOrError_returns_start_event_when_null_proposed_and_one_StartEvent()
    {
        List<string> possibleStartEvents = new List<string>() { "StartEvent" };
        string actual = ProcessHelper.GetValidStartEventOrError(null, possibleStartEvents);
        Assert.Equal("StartEvent", actual);
    }

    [Fact]
    public void GetValidStartEventOrError_returns_start_event_when_proposed_in_possibleStartEvents()
    {
        List<string> possibleStartEvents = new List<string>() { "StartEvent", "StartEvent2" };
        string actual = ProcessHelper.GetValidStartEventOrError("StartEvent", possibleStartEvents);
        Assert.Equal("StartEvent", actual);
    }

    [Fact]
    public void GetValidStartEventOrError_throws_when_proposed_and_single_StartEvent_not_matches()
    {
        List<string> possibleStartEvents = new List<string>() { "StartEvent" };
        var act = () => ProcessHelper.GetValidStartEventOrError("NotPossibleStart", possibleStartEvents);
        var ex = Assert.ThrowsAny<ProcessException>(act);
        Assert.Equal("There is no such start event as 'NotPossibleStart' in the process definition.", ex.Message);
    }

    [Fact]
    public void GetValidStartEventOrError_throws_when_proposed_null_and_multiple_possibleStartEvents()
    {
        List<string> possibleStartEvents = new List<string>() { "StartEvent", "StartEvent2" };
        var act = () => ProcessHelper.GetValidStartEventOrError(null, possibleStartEvents);
        var ex = Assert.ThrowsAny<ProcessException>(act);
        Assert.Equal(
            "There are more than one start events available. Chose one: [StartEvent, StartEvent2]",
            ex.Message
        );
    }

    [Fact]
    public void GetValidStartEventOrError_throws_when_possibleStartEvents_is_empty()
    {
        List<string> possibleStartEvents = new List<string>();
        var act = () => ProcessHelper.GetValidStartEventOrError(null, possibleStartEvents);
        var ex = Assert.ThrowsAny<ProcessException>(act);
        Assert.Equal("There is no start events in process definition. Cannot start process!", ex.Message);
    }

    [Fact]
    public void GetValidNextElementOrError_returns_next_and_no_error_when_possibleNextElements_hase_one_element()
    {
        List<string> possibleNextElements = new List<string>() { "Task2" };
        string? actual = ProcessHelper.GetValidNextElementOrError(
            null,
            possibleNextElements,
            out ProcessError? processError
        );
        Assert.Equal("Task2", actual);
        Assert.Null(processError);
    }

    [Fact]
    public void GetValidNextElementOrError_returns_next_null_and_error_when_possibleNextElements_hase_two_element()
    {
        List<string> possibleNextElements = new List<string>() { "Task2", "Task3" };
        string? actual = ProcessHelper.GetValidNextElementOrError(
            null,
            possibleNextElements,
            out ProcessError? processError
        );
        Assert.Null(actual);
        Assert.Equivalent(
            new ProcessError()
            {
                Code = "Conflict",
                Text =
                    $"There are more than one outgoing sequence flows, please select one 'System.Collections.Generic.List`1[System.String]'",
            },
            processError,
            strict: true
        );
    }

    [Fact]
    public void GetValidNextElementOrError_returns_proposed_and_no_error_when_possibleNextElements_has_one_element_matching_proposal()
    {
        List<string> possibleNextElements = new List<string>() { "Task2", "Task3" };
        string? actual = ProcessHelper.GetValidNextElementOrError(
            "Task3",
            possibleNextElements,
            out ProcessError? processError
        );
        Assert.Equal("Task3", actual);
        Assert.Null(processError);
    }

    [Fact]
    public void GetValidNextElementOrError_returns_null_and_error_when_possibleNextElements_has_no_elements_matching_proposal()
    {
        List<string> possibleNextElements = new List<string>() { "Task2", "Task3" };
        string? actual = ProcessHelper.GetValidNextElementOrError(
            "Foobar",
            possibleNextElements,
            out ProcessError? processError
        );
        Assert.Null(actual);
        Assert.Equivalent(
            new ProcessError()
            {
                Code = "Conflict",
                Text = "The proposed next element id 'Foobar' is not among the available next process elements",
            },
            processError,
            strict: true
        );
    }

    [Fact]
    public void GetValidNextElementOrError_returns_next_null_and_error_when_possibleNextElements_hase_no_element()
    {
        List<string> possibleNextElements = new List<string>();
        string? actual = ProcessHelper.GetValidNextElementOrError(
            null,
            possibleNextElements,
            out ProcessError? processError
        );
        Assert.Null(actual);
        Assert.Equivalent(
            new ProcessError()
            {
                Code = "Conflict",
                Text =
                    "There are no outgoing sequence flows from current element. Cannot find next process element. Error in bpmn file!",
            },
            processError,
            strict: true
        );
    }

    [Fact]
    public void GetSequenceFlowType_returns_flowtype_of_first_SequenceFlow()
    {
        List<SequenceFlow> sequenceFlows = new List<SequenceFlow>()
        {
            new SequenceFlow()
            {
                Id = "Flow1",
                FlowType = "AbandonCurrentMoveToNext",
                SourceRef = "Task1",
                TargetRef = "Task2",
            },
            new SequenceFlow()
            {
                Id = "Flow2",
                FlowType = "CompleteCurrentMoveToNext",
                SourceRef = "Task2",
                TargetRef = "Task3",
            },
        };
        Assert.Equal(
            ProcessSequenceFlowType.AbandonCurrentMoveToNext,
            ProcessHelper.GetSequenceFlowType(sequenceFlows)
        );
    }

    [Fact]
    public void GetSequenceFlowType_returns_second_flow_type_if_FlowType_Not_Defined_on_first_flow()
    {
        List<SequenceFlow> sequenceFlows = new List<SequenceFlow>()
        {
            new SequenceFlow()
            {
                Id = "Flow1",
                SourceRef = "Task1",
                TargetRef = "Task2",
            },
            new SequenceFlow()
            {
                Id = "Flow2",
                FlowType = "AbandonCurrentMoveToNext",
                SourceRef = "Task2",
                TargetRef = "Task3",
            },
        };
        Assert.Equal(
            ProcessSequenceFlowType.AbandonCurrentMoveToNext,
            ProcessHelper.GetSequenceFlowType(sequenceFlows)
        );
    }

    [Fact]
    public void GetSequenceFlowType_returns_CompleteCurrentMoveToNext_if_FlowType_Not_Defined()
    {
        List<SequenceFlow> sequenceFlows = new List<SequenceFlow>()
        {
            new SequenceFlow()
            {
                Id = "Flow1",
                SourceRef = "Task1",
                TargetRef = "Task2",
            },
            new SequenceFlow()
            {
                Id = "Flow2",
                SourceRef = "Task2",
                TargetRef = "Task3",
            },
        };
        Assert.Equal(
            ProcessSequenceFlowType.CompleteCurrentMoveToNext,
            ProcessHelper.GetSequenceFlowType(sequenceFlows)
        );
    }

    [Fact]
    public void GetSequenceFlowType_returns_CompleteCurrentMoveToNext_if_Unknown_FlowTypes()
    {
        List<SequenceFlow> sequenceFlows = new List<SequenceFlow>()
        {
            new SequenceFlow()
            {
                Id = "Flow1",
                SourceRef = "Task1",
                TargetRef = "Task2",
                FlowType = "FooFlowType",
            },
            new SequenceFlow()
            {
                Id = "Flow2",
                SourceRef = "Task2",
                TargetRef = "Task3",
                FlowType = "BarFlowType",
            },
        };
        Assert.Equal(
            ProcessSequenceFlowType.CompleteCurrentMoveToNext,
            ProcessHelper.GetSequenceFlowType(sequenceFlows)
        );
    }
}
