using Altinn.Studio.Designer.Models.Dto;

namespace Altinn.Studio.Designer.Services.Models;

/// <summary>
/// The result of a change set from the assistant: <see cref="Refused"/> or <see cref="Taken"/>.
/// </summary>
public abstract record AssistantChangesResult
{
    private AssistantChangesResult() { }

    /// <summary>
    /// Designer refused the change set and wrote nothing.
    /// </summary>
    /// <param name="Status">Why Designer refused the change set.</param>
    public sealed record Refused(AssistantWorkflowStatus Status) : AssistantChangesResult;

    /// <summary>
    /// Designer took the change set.
    /// </summary>
    /// <param name="Response">What Designer did with the change set.</param>
    public sealed record Taken(AssistantChangesResponse Response) : AssistantChangesResult;
}
