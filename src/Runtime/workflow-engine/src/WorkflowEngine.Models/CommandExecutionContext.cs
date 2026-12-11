using System.Diagnostics;
using System.Text.Json;
using WorkflowEngine.Models.Abstractions;
using WorkflowEngine.Models.Exceptions;

namespace WorkflowEngine.Models;

/// <summary>
/// Everything a command needs to execute a step.
/// </summary>
public sealed record CommandExecutionContext
{
    /// <summary>
    /// The parent workflow.
    /// </summary>
    public required Workflow Workflow { get; init; }

    /// <summary>
    /// The step being executed.
    /// </summary>
    public required Step Step { get; init; }

    /// <summary>
    /// The raw command configuration (from <see cref="CommandDefinition.Data"/>), for logging/diagnostics.
    /// </summary>
    public JsonElement? RawCommandData { get; init; }

    /// <summary>
    /// The deserialized command data, typed according to the command's <see cref="ICommand.CommandDataType"/>.
    /// </summary>
    public object? TypedCommandData { get; init; }

    /// <summary>
    /// The deserialized workflow context, typed according to the command's <see cref="ICommand.WorkflowContextType"/>.
    /// </summary>
    public object? TypedWorkflowContext { get; init; }

    /// <summary>
    /// State output from the previous step (or <see cref="Workflow.InitialState"/> for the first step).
    /// </summary>
    public string? StateIn { get; init; }

    /// <summary>
    /// The absolute instant the engine stops waiting for <em>this attempt</em> and treats it as a
    /// retryable failure — derived from <see cref="CommandDefinition.MaxExecutionTime"/> (or the engine
    /// default) at the moment execution started.
    /// </summary>
    /// <remarks>
    /// The cancellation token enforces this but only reports being cut off. The deadline lets a command
    /// decide beforehand — with 10 seconds left and a 30-second call to make, deferring for a fresh
    /// attempt beats starting work it cannot finish. Distinct from <see cref="WaitDeadline"/>, which
    /// bounds the whole wait rather than one attempt.
    /// </remarks>
    public DateTimeOffset? ExecutionDeadline { get; init; }

    /// <summary>
    /// The absolute instant this step's wait budget runs out, or <c>null</c> before its first deferral.
    /// Lets a deferring command pace itself against the budget it actually has — and give up early,
    /// deliberately, rather than being failed by the engine when the budget expires.
    /// </summary>
    /// <remarks>
    /// A deadline rather than a remaining duration, which would start aging the instant it is computed.
    /// Pair with <see cref="Step.DeferCount"/>. Decide whether to give up with
    /// <see cref="IsFinalWaitCheck"/>, not by comparing this with the clock.
    /// </remarks>
    public DateTimeOffset? WaitDeadline { get; init; }

    /// <summary>
    /// <c>true</c> when this attempt is the step's final check: deferring from it fails the step as
    /// expired. While <c>false</c>, a deferral always gets another run.
    /// </summary>
    public bool IsFinalWaitCheck { get; init; }

    /// <summary>
    /// <c>true</c> when an earlier attempt of this step may have done its work without the engine recording how it
    /// ended: one failed or timed out, or a shutdown, a cancellation or the reclaim sweep cut one off. It stays
    /// <c>true</c> on re-checks after a deferral until the step completes.
    /// </summary>
    /// <remarks>
    /// A <c>true</c> can be wrong, for example after an attempt that failed before it reached the command. Technical
    /// guide: "An earlier attempt the engine did not settle".
    /// </remarks>
    public bool EarlierAttemptUnsettled { get; init; }

    /// <summary>
    /// What the rendezvous produced for this step; <c>null</c> for a step that receives from no mailbox. Read
    /// per attempt rather than carried on the step — safe because delivery existence at the position is frozen
    /// before the receiver becomes runnable.
    /// </summary>
    public MailboxReceipt? MailboxReceipt { get; init; }

    /// <summary>
    /// Parent trace context for distributed tracing.
    /// </summary>
    public ActivityContext? ParentTraceContext { get; init; }

    /// <summary>
    /// Gets the pre-deserialized command data, cast to <typeparamref name="T"/>.
    /// </summary>
    public T GetCommandData<T>()
        where T : class =>
        TypedCommandData as T
        ?? throw new CommandDataTypeMismatchException(
            $"Command data is not of type {typeof(T).Name}. Actual: {TypedCommandData?.GetType().Name ?? "null"}"
        );

    /// <summary>
    /// Gets the pre-deserialized workflow context, cast to <typeparamref name="T"/>.
    /// </summary>
    public T GetWorkflowContext<T>()
        where T : class =>
        TypedWorkflowContext as T
        ?? throw new CommandDataTypeMismatchException(
            $"Workflow context is not of type {typeof(T).Name}. Actual: {TypedWorkflowContext?.GetType().Name ?? "null"}"
        );
}
