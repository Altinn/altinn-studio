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
/// that a late reply releases counts its retries from its creation. A deferral uses none of the step's retries. The
/// step's wait budget, a day by default, counts from its first deferral. When it runs out, the engine fails the step,
/// which then needs a resume.
/// </remarks>
internal static class UnreadableCallback
{
    /// <summary>
    /// The deferral for a callback this pod cannot read.
    /// </summary>
    public static DeferredWorkflowEngineCommandResult Defer(AppCallbackPayload payload, string reason) =>
        new()
        {
            Delay = Delay(payload.DeferCount),
            Reason = reason,
            CallbackUnreadable = true,
        };

    /// <summary>
    /// Starts at 5 seconds, since a rolling deploy usually ends within minutes, and doubles with each deferral up to
    /// 5 minutes, for the longer wait after a rollback.
    /// </summary>
    internal static TimeSpan Delay(int deferCount) =>
        TimeSpan.FromSeconds(Math.Min(5 * Math.Pow(2, Math.Clamp(deferCount, 0, 6)), 300));
}
