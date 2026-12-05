namespace WorkflowEngine.Data;

/// <summary>
/// Picks the failed workflows of one namespace that failed the same way: on the same step, with the same labels on
/// it, and with the same HTTP status and error type in the step's last error. <c>null</c> for <paramref name="HttpStatusCode"/> or
/// <paramref name="ErrorType"/> matches errors that recorded none, not every error.
/// </summary>
/// <param name="StepOperationId">The operation id of the failed step.</param>
/// <param name="StepLabels">The labels of the failed step, all of them. Empty for a step without labels.</param>
/// <param name="HttpStatusCode">The HTTP status of the step's last error.</param>
/// <param name="ErrorType">The error type of the step's last error.</param>
/// <param name="MessageContains">Text the last error's message must contain, or <c>null</c> for any message.</param>
/// <param name="NormalizedMessage">The message variant the last error must belong to, or <c>null</c> for any.</param>
/// <param name="FailedFrom">Only workflows that failed at or after this instant, or <c>null</c> for no lower bound.</param>
/// <param name="FailedBefore">Only workflows that failed before this instant.</param>
internal sealed record WorkflowFailureSelection(
    string StepOperationId,
    IReadOnlyDictionary<string, string> StepLabels,
    int? HttpStatusCode,
    string? ErrorType,
    string? MessageContains,
    string? NormalizedMessage,
    DateTimeOffset? FailedFrom,
    DateTimeOffset FailedBefore
);

/// <summary>
/// The failed workflows of one namespace that failed the same way, counted.
/// </summary>
internal sealed record WorkflowFailureGroup(
    string StepOperationId,
    IReadOnlyDictionary<string, string> StepLabels,
    int? HttpStatusCode,
    string? ErrorType,
    int Count,
    DateTimeOffset FirstFailedAt,
    DateTimeOffset LastFailedAt,
    string? SampleMessage,
    Guid SampleWorkflowId,
    string? SampleCollectionKey,
    int VariantCount,
    IReadOnlyList<WorkflowFailureVariant> Variants
);

/// <summary>
/// The workflows of one failure group whose last error message is the same once the parts that differ per failure
/// are replaced, counted.
/// </summary>
internal sealed record WorkflowFailureVariant(
    string NormalizedMessage,
    int Count,
    DateTimeOffset FirstFailedAt,
    DateTimeOffset LastFailedAt,
    Guid SampleWorkflowId,
    string? SampleCollectionKey
);

/// <summary>
/// What a bulk resume did.
/// </summary>
/// <param name="Resumed">The selected workflows that were resumed, in the order they are released.</param>
/// <param name="CascadeResumed">The dependents left in DependencyFailed by those workflows, resumed with them.</param>
/// <param name="LastReleaseAt">When the last of <paramref name="Resumed"/> becomes runnable, or <c>null</c> when none was resumed.</param>
/// <param name="Remaining">How many workflows still match the selection.</param>
internal sealed record BulkResumeResult(
    IReadOnlyList<Guid> Resumed,
    IReadOnlyList<Guid> CascadeResumed,
    DateTimeOffset? LastReleaseAt,
    int Remaining
);
