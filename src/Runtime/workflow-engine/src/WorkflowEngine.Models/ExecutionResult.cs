namespace WorkflowEngine.Models;

/// <summary>
/// The outcome of a single command execution. Returned by <see cref="Abstractions.ICommand.Execute"/>
/// and consumed by the engine to decide whether to advance, retry, or fail the step.
/// </summary>
/// <param name="Status">The classification of the outcome.</param>
/// <param name="Message">Optional message describing the outcome (used for logs and step error history).</param>
/// <param name="Exception">Optional exception associated with a failed outcome.</param>
/// <param name="HttpStatusCode">Optional HTTP status code captured from the underlying transport.</param>
/// <param name="DeferDelay">For <see cref="ExecutionStatus.Deferred"/> outcomes: how long to wait before re-executing the step (this deferral only — see <see cref="CommandDefinition.WaitBudget"/> for the total).</param>
/// <param name="StateOut">For <see cref="ExecutionStatus.Success"/> and <see cref="ExecutionStatus.Deferred"/> outcomes: the state the step produced, stored as <see cref="Step.StateOut"/>. <c>null</c> keeps the step's current state.</param>
/// <param name="ErrorType">For failed outcomes: a short name for the kind of failure, stored as <see cref="ErrorEntry.ErrorType"/>. It must be the same for every failure with the same cause, so it holds no identifiers or other per-attempt values.</param>
public record struct ExecutionResult(
    ExecutionStatus Status,
    string? Message = null,
    Exception? Exception = null,
    int? HttpStatusCode = null,
    TimeSpan? DeferDelay = null,
    string? StateOut = null,
    string? ErrorType = null
)
{
    /// <summary>
    /// Creates a successful execution result.
    /// </summary>
    /// <param name="state">
    /// Optional state the step produced. The engine hands it to the next step as
    /// <see cref="CommandExecutionContext.StateIn"/>.
    /// </param>
    public static ExecutionResult Success(string? state = null) => new(ExecutionStatus.Success, StateOut: state);

    /// <summary>
    /// Creates a canceled execution result.
    /// </summary>
    public static ExecutionResult Canceled() => new(ExecutionStatus.Canceled);

    /// <summary>
    /// Creates a retryable error execution result. This indicates a failure that may succeed when retried.
    /// </summary>
    public static ExecutionResult RetryableError(
        string message,
        Exception? exception = null,
        int? httpStatusCode = null,
        string? errorType = null
    ) => new(ExecutionStatus.RetryableError, message, exception, httpStatusCode, ErrorType: errorType);

    /// <summary>
    /// Creates a retryable error execution result. This indicates a failure that may succeed when retried.
    /// </summary>
    public static ExecutionResult RetryableError(Exception exception) =>
        new(ExecutionStatus.RetryableError, exception.Message, exception);

    /// <summary>
    /// Creates a critical error execution result. This is a non-recoverable error that should not be retried.
    /// </summary>
    public static ExecutionResult CriticalError(
        string message,
        Exception? exception = null,
        int? httpStatusCode = null,
        string? errorType = null
    ) => new(ExecutionStatus.CriticalError, message, exception, httpStatusCode, ErrorType: errorType);

    /// <summary>
    /// Creates a critical error execution result. This is a non-recoverable error that should not be retried.
    /// </summary>
    public static ExecutionResult CriticalError(Exception exception) =>
        new(ExecutionStatus.CriticalError, exception.Message, exception);

    /// <summary>
    /// Creates a deferred execution result: the command ran without error, but the outcome it is
    /// waiting for is not available yet. The engine parks the step in
    /// <see cref="PersistentItemStatus.Waiting"/> and re-executes it after <paramref name="delay"/>,
    /// releasing the worker slot in the meantime. Deferrals are not failures — they record no error
    /// history and reset the step's retry counter — but their total wall-clock time is bounded by the
    /// step's wait budget (<see cref="CommandDefinition.WaitBudget"/> or the engine default).
    /// </summary>
    /// <param name="delay">
    /// How long to wait before executing this step again. Clamped up to
    /// <see cref="EngineSettings.MinStepDeferDelay"/> and down to the remaining wait budget.
    /// </param>
    /// <param name="message">
    /// Optional description of what the command is waiting for. Persisted as the step's
    /// <see cref="Step.LastDeferReason"/> and surfaced on status reads, so consumers can show why a
    /// waiting step is waiting — phrase it for a reader, not a log parser.
    /// </param>
    /// <param name="state">
    /// Optional state the step produced. The engine hands it back to this step as
    /// <see cref="CommandExecutionContext.StateIn"/> on the next attempt, so a re-check resumes from it.
    /// </param>
    public static ExecutionResult Defer(TimeSpan delay, string? message = null, string? state = null) =>
        new(ExecutionStatus.Deferred, message, DeferDelay: delay, StateOut: state);
};
