namespace Altinn.App.Core.Internal.WorkflowEngine;

/// <summary>
/// Thrown when this pod cannot read the callback state or a command payload, which the app signed or wrote itself: it
/// has a field this pod does not know, lacks one it needs, or is not valid JSON. A newer version of the app may have
/// written it, so the callback controller defers the step, as <see cref="UnreadableCallback"/> describes, and does not
/// fail it.
/// </summary>
internal sealed class WorkflowCallbackUnreadableException(string message, Exception innerException)
    : Exception(message, innerException);
