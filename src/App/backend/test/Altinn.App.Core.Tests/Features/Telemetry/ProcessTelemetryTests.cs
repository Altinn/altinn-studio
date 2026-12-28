using System.Diagnostics;
using Altinn.App.Core.Models.Process;

namespace Altinn.App.Core.Tests.Features.Telemetry;

public class ProcessTelemetryTests
{
    [Theory]
    [InlineData(ProcessErrorType.Conflict)]
    [InlineData(ProcessErrorType.Unauthorized)]
    public void ExpectedRefusal_RecordsOutcomeWithoutMarkingSpanAsFailed(ProcessErrorType outcome)
    {
        using var sink = new TelemetrySink();
        using var activity = new Activity("process.next");

        sink.Object.SetProcessChangeResult(
            activity,
            new ProcessChangeResult { ErrorType = outcome, ErrorMessage = "Validation details" }
        );

        Assert.Equal(outcome.ToString(), activity.GetTagItem("altinn.process.error.type"));
        Assert.Equal(ActivityStatusCode.Unset, activity.Status);
        Assert.Null(activity.GetTagItem("error.type"));
        Assert.Null(activity.StatusDescription);
        Assert.Empty(activity.Events);
    }

    [Theory]
    [InlineData(null, "process_change_failed")]
    [InlineData(WorkflowFailureKind.StepFailed, "workflow_step_failed")]
    [InlineData(WorkflowFailureKind.DependencyFailed, "workflow_dependency_failed")]
    [InlineData(WorkflowFailureKind.EngineFault, "workflow_engine_fault")]
    [InlineData(WorkflowFailureKind.Timeout, "workflow_timeout")]
    public void InternalFailure_RecordsFailureTypeWithoutFailureDetails(WorkflowFailureKind? kind, string expected)
    {
        using var sink = new TelemetrySink();
        using var activity = new Activity("process.next");

        sink.Object.SetProcessChangeResult(
            activity,
            new ProcessChangeResult
            {
                ErrorType = ProcessErrorType.Internal,
                ErrorMessage = "Sensitive details",
                WorkflowFailure = kind is { } value ? new WorkflowFailure { Kind = value } : null,
            }
        );

        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.Equal(expected, activity.GetTagItem("error.type"));
        Assert.DoesNotContain("Sensitive details", activity.StatusDescription, StringComparison.Ordinal);
        Assert.Empty(activity.Events);
    }
}
