namespace WorkflowEngine.Models;

/// <summary>
/// Response returned from a bulk resume.
/// </summary>
/// <param name="ResumedAt">When the workflows were resumed. They share it as their <c>resumedAt</c>.</param>
/// <param name="Resumed">Database IDs of the selected workflows that were resumed, in the order they are released.</param>
/// <param name="CascadeResumed">Database IDs of the dependent workflows that were resumed alongside them.</param>
/// <param name="LastReleaseAt">
/// When the last of <paramref name="Resumed"/> becomes runnable, or <c>null</c> when none was resumed. Pass it as
/// <see cref="ResumeFailedWorkflowsRequest.ReleaseAfter"/> to keep the same pace across requests.
/// </param>
/// <param name="Remaining">How many failed workflows still match the selection.</param>
/// <param name="ContinueAt">
/// Set when a paced request resumed fewer workflows than its limit because the next release would be more than
/// <see cref="ResumeFailedWorkflowsRequest.MaxReleaseDelay"/> ahead: the earliest time a request with the same pace
/// and the same <see cref="ResumeFailedWorkflowsRequest.ReleaseAfter"/> chain resumes the next one. <c>null</c>
/// otherwise.
/// </param>
public sealed record ResumeFailedWorkflowsResponse(
    DateTimeOffset ResumedAt,
    IReadOnlyList<Guid> Resumed,
    IReadOnlyList<Guid> CascadeResumed,
    DateTimeOffset? LastReleaseAt,
    int Remaining,
    DateTimeOffset? ContinueAt
);
