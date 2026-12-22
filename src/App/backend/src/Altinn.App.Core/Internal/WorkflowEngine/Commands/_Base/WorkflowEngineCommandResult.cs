namespace Altinn.App.Core.Internal.WorkflowEngine.Commands;

internal abstract class WorkflowEngineCommandResult { }

internal sealed record ProcessNextContinuation(string? Action);

internal sealed class SuccessfulWorkflowEngineCommandResult : WorkflowEngineCommandResult
{
    // A successor must start from the state published by the committed save.
    public ProcessNextContinuation? ProcessNextContinuation { get; init; }

    public ServiceTaskContinuation? ServiceTaskContinuation { get; init; }
}

// Storage may return a different verdict if another attempt committed first.
internal sealed class DecidedWorkflowEngineCommandResult : WorkflowEngineCommandResult
{
    public required ServiceTaskVerdict Verdict { get; init; }

    public required Func<ServiceTaskVerdict, WorkflowEngineCommandResult> Derive { get; init; }
}

internal sealed class CommittedRunWorkflowEngineCommandResult : WorkflowEngineCommandResult
{
    public required Func<ServiceTaskVerdict, WorkflowEngineCommandResult> Derive { get; init; }
}

/// <summary>
/// The command ran without error, but the outcome it awaits is not available yet. The engine runs
/// the command again after the delay. The controller returns the incoming state without saving changes.
/// </summary>
internal sealed class DeferredWorkflowEngineCommandResult : WorkflowEngineCommandResult
{
    /// <summary>
    /// How long the engine should wait before executing the command again.
    /// </summary>
    public required TimeSpan Delay { get; init; }

    /// <summary>
    /// Optional description of what is being waited for, forwarded to the engine log.
    /// </summary>
    public string? Reason { get; init; }

    /// <summary>
    /// The pod could not read the callback, so no handler ran. The instance can then hold data types this pod does not
    /// have, so do not look for changes in it.
    /// </summary>
    public bool CallbackUnreadable { get; init; }
}

internal sealed class FailedWorkflowEngineCommandResult : WorkflowEngineCommandResult
{
    public readonly string ErrorMessage;
    public readonly string ExceptionType;

    /// <summary>The reason code the failure was given, if any.</summary>
    public readonly string? ReasonCode;
    public readonly bool NonRetryable;
    public readonly Exception? Exception;

    /// <summary>
    /// Whether an exception the command didn't expect was a 403. A failure that app code or a built-in task returned
    /// gives its own reason, and its 403 can come from a service the app's policy has no say over.
    /// </summary>
    public readonly bool ServiceOwnerAuthorizationDenied;

    public static FailedWorkflowEngineCommandResult Retryable(Exception exception) =>
        Retryable(exception, exception.Message);

    public static FailedWorkflowEngineCommandResult Retryable(Exception exception, string errorMessage) =>
        new(
            errorMessage,
            exception.GetType().Name,
            reasonCode: null,
            nonRetryable: false,
            exception,
            ServiceOwnerAuthorizationDiagnostics.IsForbidden(exception)
        );

    public static FailedWorkflowEngineCommandResult Retryable(
        string errorMessage,
        string? reasonCode = null,
        Exception? exception = null
    ) => new(errorMessage, reasonCode ?? exception?.GetType().Name, reasonCode, nonRetryable: false, exception);

    public static FailedWorkflowEngineCommandResult Permanent(
        string errorMessage,
        string? reasonCode = null,
        Exception? exception = null
    ) => new(errorMessage, reasonCode ?? exception?.GetType().Name, reasonCode, nonRetryable: true, exception);

    private FailedWorkflowEngineCommandResult(
        string errorMessage,
        string? exceptionType,
        string? reasonCode,
        bool nonRetryable,
        Exception? exception,
        bool serviceOwnerAuthorizationDenied = false
    )
    {
        ErrorMessage = errorMessage;
        ExceptionType = exceptionType ?? "Not specified";
        ReasonCode = reasonCode;
        NonRetryable = nonRetryable;
        Exception = exception;
        ServiceOwnerAuthorizationDenied = serviceOwnerAuthorizationDenied;
    }
}
