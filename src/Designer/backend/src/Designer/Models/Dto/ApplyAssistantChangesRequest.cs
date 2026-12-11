using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Altinn.Studio.Designer.Models.Assistant;

namespace Altinn.Studio.Designer.Models.Dto;

/// <summary>
/// The change set of an answer from the assistant, which Designer writes into the developer's working copy.
/// </summary>
public sealed class ApplyAssistantChangesRequest
{
    /// <summary>
    /// The branch that the working copy was on when the run started. Designer writes nothing if the working copy is
    /// on another branch now.
    /// </summary>
    [Required]
    public required string Branch { get; init; }

    /// <summary>
    /// The files that the assistant changed.
    /// </summary>
    [Required]
    public required List<AssistantFileChange> Changes { get; init; }
}
