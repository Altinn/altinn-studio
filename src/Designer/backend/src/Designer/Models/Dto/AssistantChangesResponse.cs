using System.Collections.Generic;

namespace Altinn.Studio.Designer.Models.Dto;

/// <summary>
/// What Designer did with the change set of an answer from the assistant.
/// </summary>
/// <param name="FilesChanged">The files that the working copy has from the change set. Empty if Designer wrote nothing.</param>
/// <param name="Notice">The sentence for the developer that says why Designer wrote nothing, or null.</param>
public sealed record AssistantChangesResponse(IReadOnlyList<string> FilesChanged, string? Notice);
