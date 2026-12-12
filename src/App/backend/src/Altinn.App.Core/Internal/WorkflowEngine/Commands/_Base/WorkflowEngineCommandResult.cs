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
}

internal sealed class FailedWorkflowEngineCommandResult : WorkflowEngineCommandResult
{
    public readonly string ErrorMessage;
    public readonly string ExceptionType;
    public readonly bool NonRetryable;
    public readonly Exception? Exception;

    public bool ServiceOwnerAuthorizationDenied => ServiceOwnerAuthorizationDiagnostics.IsForbidden(Exception);

    public static FailedWorkflowEngineCommandResult Retryable(Exception exception) =>
        new(exception.Message, exception.GetType().Name, nonRetryable: false, exception);

    public static FailedWorkflowEngineCommandResult Retryable(string errorMessage, string? exceptionType = null) =>
        new(errorMessage, exceptionType, nonRetryable: false);

    public static FailedWorkflowEngineCommandResult Permanent(string errorMessage, string? exceptionType = null) =>
        new(errorMessage, exceptionType, nonRetryable: true);

    /// <summary>
    /// Creates a non-retryable failure from a caught exception that no retry would get past, such as one from app
    /// code that has no result to return.
    /// </summary>
    public static FailedWorkflowEngineCommandResult Permanent(Exception exception, string errorMessage) =>
        new(errorMessage, exception.GetType().Name, nonRetryable: true, exception);

    private FailedWorkflowEngineCommandResult(
        string errorMessage,
        string? exceptionType,
        bool nonRetryable,
        Exception? exception = null
    )
    {
        ErrorMessage = errorMessage;
        ExceptionType = exceptionType ?? "Not specified";
        NonRetryable = nonRetryable;
        Exception = exception;
    }
}
