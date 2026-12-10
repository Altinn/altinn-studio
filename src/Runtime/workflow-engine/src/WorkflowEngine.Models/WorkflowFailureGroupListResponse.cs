namespace WorkflowEngine.Models;

/// <summary>
/// The namespace's failed workflows, grouped by how they failed.
/// </summary>
/// <param name="EvaluatedAt">
/// The instant the groups count up to: the engine's clock when it read them, or the <c>failedBefore</c> of the
/// request when that is earlier. Pass it as <see cref="ResumeFailedWorkflowsRequest.FailedBefore"/> to resume the
/// workflows a group counted, and none that failed afterwards. A failure that was being saved while the groups were
/// read failed before this instant without being counted, so the resume can take more workflows than the count.
/// </param>
/// <param name="Groups">The groups, largest first.</param>
public sealed record WorkflowFailureGroupListResponse(
    DateTimeOffset EvaluatedAt,
    IReadOnlyList<WorkflowFailureGroupResponse> Groups
);

/// <summary>
/// The failed workflows that failed the same way: on the same step, with the same labels on it, and with the same
/// HTTP status and error type in the step's last error.
/// </summary>
/// <param name="StepOperationId">The operation id of the failed step.</param>
/// <param name="StepLabels">The labels of the failed step. Empty when it has none.</param>
/// <param name="HttpStatusCode">The HTTP status of the step's last error, or <c>null</c> when it recorded none.</param>
/// <param name="ErrorType">The error type of the step's last error, or <c>null</c> when it recorded none.</param>
/// <param name="Count">How many workflows are in the group.</param>
/// <param name="FirstFailedAt">When the first of them failed.</param>
/// <param name="LastFailedAt">When the last of them failed.</param>
/// <param name="SampleMessage">The last error's message from the newest failure in the group, cut to 2000 characters.</param>
/// <param name="SampleWorkflowId">Database ID of the workflow <paramref name="SampleMessage"/> came from.</param>
/// <param name="SampleCollectionKey">That workflow's collection key, or <c>null</c> when it has none.</param>
/// <param name="MessageVariantCount">
/// How many different messages the group's failures have, once the parts that differ per failure are replaced.
/// More than one can mean that the group holds more than one cause.
/// </param>
/// <param name="MessageVariants">
/// The group's largest message variants, largest first. All of them when there are at most 20, and then their
/// counts add up to <paramref name="Count"/>.
/// </param>
public sealed record WorkflowFailureGroupResponse(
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
    int MessageVariantCount,
    IReadOnlyList<WorkflowFailureMessageVariantResponse> MessageVariants
);

/// <summary>
/// The failures of one group that have the same message once the parts that differ per failure are replaced.
/// </summary>
/// <param name="NormalizedMessage">
/// The last error's message with UUIDs, trace ids, timestamps, long hex strings and numbers of four digits or more
/// replaced by an asterisk, cut to 500 characters. Empty when the step recorded no message. Pass it as
/// <see cref="ResumeFailedWorkflowsRequest.NormalizedMessage"/> to resume this variant only.
/// </param>
/// <param name="Count">How many workflows are in the variant.</param>
/// <param name="FirstFailedAt">When the first of them failed.</param>
/// <param name="LastFailedAt">When the last of them failed.</param>
/// <param name="SampleWorkflowId">Database ID of the newest failure in the variant.</param>
/// <param name="SampleCollectionKey">That workflow's collection key, or <c>null</c> when it has none.</param>
public sealed record WorkflowFailureMessageVariantResponse(
    string NormalizedMessage,
    int Count,
    DateTimeOffset FirstFailedAt,
    DateTimeOffset LastFailedAt,
    Guid SampleWorkflowId,
    string? SampleCollectionKey
);
