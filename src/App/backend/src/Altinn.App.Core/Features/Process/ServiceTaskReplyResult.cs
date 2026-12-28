namespace Altinn.App.Core.Features.Process;

/// <summary>
/// What an external stage's reply handler returns: anything a service task step returns
/// (<see cref="ServiceTaskResult"/>, the whole vocabulary below this type), plus <see cref="AwaitNextReply"/>.
/// </summary>
public abstract record ServiceTaskReplyResult
{
    /// <summary>
    /// Declares no constructor an app can call, closing the vocabulary: the runtime maps each answer by type
    /// and has nothing to give a subtype it does not know.
    /// </summary>
    /// <remarks>
    /// Only the public API approval file notices a widening, and only in CI. The record copy constructor stays
    /// reachable, so each result mapper fails an unknown result permanently.
    /// </remarks>
    private protected ServiceTaskReplyResult() { }

    /// <summary>
    /// This reply is handled; run the handler again for the next one. Data changes are saved, so the next
    /// reply's handler sees them.
    /// </summary>
    public static ServiceTaskReplyResult AwaitNextReply() => ServiceTaskAwaitNextReplyResult.Instance;

    /// <summary>
    /// Done with the replies: the reply address closes and the next item runs, or, after the last item, the task
    /// ends with the default flow.
    /// </summary>
    public static ServiceTaskReplyResult Completed() => ServiceTaskResult.Completed();

    /// <summary>
    /// Ends the task now: the reply address closes, later items never run, and the process moves on.
    /// </summary>
    /// <param name="action">
    /// Optional process action that picks the next flow (e.g. "reject"). When null, the default flow is used.
    /// </param>
    public static ServiceTaskReplyResult EndTask(string? action = null) => ServiceTaskResult.EndTask(action);

    /// <summary>
    /// The handler ran without error, but cannot answer this reply yet: run it again with the same reply after
    /// <paramref name="delay"/>.
    /// </summary>
    /// <param name="delay">How long to wait before the handler runs again.</param>
    /// <param name="reason">
    /// Optional description of what is being waited for, surfaced on status reads. Phrase it for a reader.
    /// </param>
    public static ServiceTaskReplyResult Defer(TimeSpan delay, string? reason = null) =>
        ServiceTaskResult.Defer(delay, reason);

    /// <summary>
    /// A transient failure: the workflow engine runs the handler again with the same reply, with backoff.
    /// </summary>
    /// <param name="errorMessage">Human-readable error message describing the failure.</param>
    /// <param name="exception">
    /// The exception behind the failure, if any. The runtime logs the failure once, with it: at error level for a
    /// permanent failure and as a warning for a retryable one, so a handler need not log it.
    /// </param>
    public static ServiceTaskReplyResult FailedRetryable(string errorMessage, Exception? exception = null) =>
        ServiceTaskResult.FailedRetryable(errorMessage, exception);

    /// <summary>
    /// A failure no retry fixes: the step fails and the reply address stays open, so a resume can run the
    /// handler again.
    /// </summary>
    /// <param name="errorMessage">Human-readable error message describing the failure.</param>
    /// <param name="exception">
    /// The exception behind the failure, if any. The runtime logs the failure once, with it: at error level for a
    /// permanent failure and as a warning for a retryable one, so a handler need not log it.
    /// </param>
    public static ServiceTaskReplyResult FailedPermanent(string errorMessage, Exception? exception = null) =>
        ServiceTaskResult.FailedPermanent(errorMessage, exception);
}

/// <summary>
/// A reply handler handled its reply and waits for the next. Created via
/// <see cref="ServiceTaskReplyResult.AwaitNextReply"/>.
/// </summary>
public sealed record ServiceTaskAwaitNextReplyResult : ServiceTaskReplyResult
{
    internal static readonly ServiceTaskAwaitNextReplyResult Instance = new();

    private ServiceTaskAwaitNextReplyResult() { }
}
