using System.IO;

namespace Altinn.Studio.Designer.Services.Implementation.Assistant;

/// <summary>
/// Marks a working copy that has changes from the assistant, so the next commit names the assistant as co-author.
/// <para>
/// The commit happens in a later request, often on another replica, when the changes are only files. The flag is a
/// file in the git folder of the working copy: git ignores it, it never shows as a change, and every replica sees
/// it. Studio commits all changes at once, so a commit after an apply holds all of the assistant's changes. A commit
/// after the developer reverted the assistant's changes by hand still gets the trailer.
/// </para>
/// </summary>
internal static class AssistantAttribution
{
    internal const string Trailer = "Co-authored-by: Studio Assistant <assistant@noreply.altinn.studio>";

    private const string FlagFileName = "studio-assistant-changes";

    internal static void Mark(string gitDirectory) => File.WriteAllBytes(FlagPath(gitDirectory), []);

    internal static bool IsMarked(string gitDirectory) => File.Exists(FlagPath(gitDirectory));

    internal static void Clear(string gitDirectory) => File.Delete(FlagPath(gitDirectory));

    /// <summary>
    /// The commit message, with the trailer if the working copy has changes from the assistant.
    /// </summary>
    internal static string WithTrailer(string gitDirectory, string? message)
    {
        if (!IsMarked(gitDirectory))
        {
            return message ?? string.Empty;
        }

        return string.IsNullOrWhiteSpace(message) ? Trailer : $"{message.TrimEnd()}\n\n{Trailer}";
    }

    private static string FlagPath(string gitDirectory) => Path.Combine(gitDirectory, FlagFileName);
}
