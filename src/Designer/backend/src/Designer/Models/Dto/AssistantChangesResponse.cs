using System.Collections.Generic;

namespace Altinn.Studio.Designer.Models.Dto;

/// <summary>
/// What Designer did with the change set of an answer from the assistant. Designer writes all of the change set, or
/// nothing.
/// </summary>
/// <param name="FilesChanged">The files that the working copy has from the change set. Empty if Designer wrote nothing.</param>
/// <param name="Conflicts">The files that the developer changed while the assistant worked. Designer wrote nothing if
/// there are any.</param>
/// <param name="BranchChanged">True if Designer wrote nothing because the working copy is on another branch than the
/// one the assistant got.</param>
public sealed record AssistantChangesResponse(
    IReadOnlyList<string> FilesChanged,
    IReadOnlyList<string> Conflicts,
    bool BranchChanged
);
