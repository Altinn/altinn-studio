using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;

namespace Altinn.App.Core.Internal.WorkflowEngine;

/// <summary>
/// What a pod answers a callback it cannot read: a command it does not have, or callback state or a command payload
/// it cannot deserialize. During a rolling deploy, or after a rollback, a newer version of the app may have planned or
/// written it. The pod defers the step, so it runs once the engine reaches a pod that reads it.
/// </summary>
/// <remarks>
/// A deferral, not a retryable error: a step may set a retry strategy with few retries or none, and a receive step
/// that a late reply releases counts its retries from its creation. A deferral resets the step's retries, and its wait
/// budget, a day by default, counts from the first one. On the step's final wait check a deferral would fail it, so
/// the pod reports a retryable failure instead, and the step's retry strategy, a day by default, counts from its last
/// deferral. Then the step fails and needs a resume.
/// </remarks>
internal static class UnreadableCallback
{
    /// <summary>The exception type a pod reports when it cannot read a callback on its final wait check.</summary>
    public const string ExceptionType = "UnreadableCallback";

    /// <summary>
    /// The deferral for a callback this pod cannot read, or a retryable failure on the step's final wait check.
    /// </summary>
    public static WorkflowEngineCommandResult Defer(AppCallbackPayload payload, string reason) =>
        payload.IsFinalWaitCheck
            ? FailedWorkflowEngineCommandResult.Retryable(reason, ExceptionType)
            : new DeferredWorkflowEngineCommandResult { Delay = Delay(payload.DeferCount), Reason = reason };

    /// <summary>
    /// Starts at 5 seconds, since a rolling deploy usually ends within minutes, and doubles with each deferral up to
    /// 5 minutes, for the longer wait after a rollback.
    /// </summary>
    internal static TimeSpan Delay(int deferCount) =>
        TimeSpan.FromSeconds(Math.Min(5 * Math.Pow(2, Math.Clamp(deferCount, 0, 6)), 300));
}
