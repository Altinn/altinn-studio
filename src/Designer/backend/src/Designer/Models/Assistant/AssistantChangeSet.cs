using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Altinn.Studio.Designer.Models.Assistant;

/// <summary>
/// A file that the assistant changed, as the change set of its answer gives it.
/// </summary>
/// <param name="Path">The path relative to the repository, with forward slashes.</param>
/// <param name="BaseSha256">The SHA-256 of the file that the assistant started from, or null for a new file.</param>
/// <param name="Content">The new content, or null for a deleted file.</param>
internal sealed record AssistantFileChange(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("baseSha256")] string? BaseSha256,
    [property: JsonPropertyName("dataBase64")] byte[]? Content
);

/// <summary>
/// What an apply of a change set did: <see cref="Applied"/>, <see cref="BranchChanged"/> or
/// <see cref="Conflict"/>. Designer applies all of the change set, or nothing.
/// </summary>
internal abstract record AssistantChangeSetOutcome
{
    private AssistantChangeSetOutcome() { }

    /// <summary>
    /// The working copy has the changes, from this apply or an earlier one.
    /// </summary>
    internal sealed record Applied : AssistantChangeSetOutcome;

    /// <summary>
    /// The working copy is on another branch than the one the assistant got.
    /// </summary>
    internal sealed record BranchChanged : AssistantChangeSetOutcome;

    /// <param name="Files">The files that the developer changed while the assistant worked.</param>
    internal sealed record Conflict(IReadOnlyList<string> Files) : AssistantChangeSetOutcome;
}

/// <summary>
/// The files of the developer's working copy, as the assistant gets them.
/// </summary>
/// <param name="Branch">The branch of the working copy.</param>
/// <param name="Files">The files that the app has: tracked and untracked, without ignored files.</param>
internal sealed record AssistantWorkingCopyFiles(string Branch, IReadOnlyList<AssistantWorkflowFile> Files);
