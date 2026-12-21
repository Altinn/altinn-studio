namespace WorkflowEngine.Models.Extensions;

/// <summary>
/// Helpers for the derived retry and wait values of a <see cref="Step"/> that depend on engine configuration.
/// </summary>
public static class StepExtensions
{
    /// <summary>
    /// The instant a step's retry allowance is measured from: the step's last deferral when it has
    /// one (so a long wait does not consume the retry budget), otherwise the previous step's
    /// completion, otherwise the step's creation, and never earlier than the workflow's last resume,
    /// since resume clears the step's retries but not the previous step's completion or the step's
    /// creation. Deliberately never <c>UpdatedAt</c>, which
    /// advances on every write-back and would slide the retry deadline forward per attempt until
    /// <see cref="RetryStrategy.MaxDuration"/> stops binding.
    /// This field-level overload exists so callers that load the anchor inputs without hydrating
    /// full <see cref="Step"/> models (e.g. the throttle sweep's park-candidate query) share the
    /// exact same rule as the workflow handler.
    /// </summary>
    public static DateTimeOffset ResolveRetryAnchor(
        DateTimeOffset? lastDeferredAt,
        DateTimeOffset? previousStepUpdatedAt,
        DateTimeOffset stepCreatedAt,
        DateTimeOffset? workflowResumedAt
    )
    {
        var anchor = lastDeferredAt ?? previousStepUpdatedAt ?? stepCreatedAt;
        return workflowResumedAt > anchor ? workflowResumedAt.Value : anchor;
    }

    extension(Step step)
    {
        /// <summary>
        /// The instant this step's retry allowance is measured from. See
        /// <see cref="StepExtensions.ResolveRetryAnchor(DateTimeOffset?, DateTimeOffset?, DateTimeOffset, DateTimeOffset?)"/>.
        /// </summary>
        public DateTimeOffset ResolveRetryAnchor(Step? previousStep, DateTimeOffset? workflowResumedAt) =>
            ResolveRetryAnchor(step.LastDeferredAt, previousStep?.UpdatedAt, step.CreatedAt, workflowResumedAt);

        /// <summary>
        /// The step's effective wait budget: its command's <see cref="CommandDefinition.WaitBudget"/>,
        /// or the engine default when the command does not specify one.
        /// </summary>
        public TimeSpan ResolveWaitBudget(EngineSettings settings) =>
            step.Command.WaitBudget ?? settings.DefaultStepWaitBudget;

        /// <summary>
        /// The absolute instant the step's wait budget runs out, or <c>null</c> before its first deferral
        /// — nothing is being waited on yet, so the whole budget is still ahead of it.
        /// </summary>
        public DateTimeOffset? ResolveWaitDeadline(EngineSettings settings) =>
            step.FirstDeferredAt?.Add(step.ResolveWaitBudget(settings));

        /// <summary>
        /// Whether the current attempt started at or past the wait deadline, so a deferral from it fails
        /// the step. Read from <see cref="Step.ExecutionStartedAt"/>, so the command and the engine's
        /// decision always agree.
        /// </summary>
        public bool IsFinalWaitCheck(EngineSettings settings) =>
            step.ExecutionStartedAt is { } startedAt
            && step.ResolveWaitDeadline(settings) is { } deadline
            && startedAt >= deadline;

        /// <summary>
        /// Whether an earlier attempt of this step may have done its work without the engine recording how it ended:
        /// one failed or timed out, or a shutdown, a cancellation or the reclaim sweep cut one off.
        /// </summary>
        public bool EarlierAttemptUnsettled => step.ErrorHistory.Count > 0 || step.InterruptedAt is not null;
    }
}
