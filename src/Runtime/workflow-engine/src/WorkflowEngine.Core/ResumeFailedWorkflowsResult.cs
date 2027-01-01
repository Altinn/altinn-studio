namespace WorkflowEngine.Core;

internal abstract record ResumeFailedWorkflowsResult
{
    private ResumeFailedWorkflowsResult() { }

    /// <summary>
    /// The request was carried out, whether or not any workflow matched it.
    /// </summary>
    internal sealed record Resumed(
        DateTimeOffset ResumedAt,
        IReadOnlyList<Guid> WorkflowIds,
        IReadOnlyList<Guid> CascadeResumed,
        DateTimeOffset? LastReleaseAt,
        int Remaining,
        DateTimeOffset? ContinueAt
    ) : ResumeFailedWorkflowsResult;

    /// <summary>
    /// The request was refused before anything was resumed.
    /// </summary>
    internal sealed record Invalid(string Message) : ResumeFailedWorkflowsResult;
}
