namespace WorkflowEngine.Models;

/// <summary>
/// The namespace's failed workflows, grouped by how they failed.
/// </summary>
/// <param name="EvaluatedAt">
/// The engine's clock when it read the groups. Pass it as <see cref="ResumeFailedWorkflowsRequest.FailedBefore"/> to
/// resume exactly the workflows a group counted, and none that failed afterwards.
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
    string? SampleCollectionKey
);
