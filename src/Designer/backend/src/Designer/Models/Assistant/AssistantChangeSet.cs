using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Altinn.Studio.Designer.Models.Assistant;

/// <summary>
/// A file that the assistant changed, as the change set of its answer gives it.
/// </summary>
/// <param name="Path">The path relative to the repository, with forward slashes.</param>
/// <param name="BaseSha256">The SHA-256 of the file that the assistant started from, or null for a new file.</param>
/// <param name="Content">The new content, or null for a deleted file.</param>
public sealed record AssistantFileChange(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("baseSha256")] string? BaseSha256,
    [property: JsonPropertyName("dataBase64")] byte[]? Content
);

/// <summary>
/// What an apply of a change set did. Designer applies all of the change set, or nothing.
/// </summary>
/// <param name="AppliedFiles">The files that the working copy now has as the assistant left them.</param>
/// <param name="ConflictingFiles">The files that the developer changed while the assistant worked.</param>
/// <param name="BranchChanged">Whether the working copy is on another branch than the one the assistant got.</param>
public sealed record AssistantChangeSetOutcome(
    IReadOnlyList<string> AppliedFiles,
    IReadOnlyList<string> ConflictingFiles,
    bool BranchChanged
);

/// <summary>
/// The files of the developer's working copy, as the assistant gets them.
/// </summary>
/// <param name="Branch">The branch of the working copy.</param>
/// <param name="Files">The files that the app has: tracked and untracked, without ignored files.</param>
public sealed record AssistantWorkingCopyFiles(string Branch, IReadOnlyList<AssistantWorkflowFile> Files);
