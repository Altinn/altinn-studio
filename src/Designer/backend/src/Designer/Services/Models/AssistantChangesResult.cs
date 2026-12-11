using Altinn.Studio.Designer.Models.Dto;

namespace Altinn.Studio.Designer.Services.Models;

/// <summary>
/// The result of a change set from the assistant.
/// </summary>
/// <param name="Status">Whether Designer took the change set.</param>
/// <param name="Response">What Designer did with the change set, if the status is
/// <see cref="AssistantWorkflowStatus.Success"/>.</param>
public sealed record AssistantChangesResult(AssistantWorkflowStatus Status, AssistantChangesResponse? Response);
