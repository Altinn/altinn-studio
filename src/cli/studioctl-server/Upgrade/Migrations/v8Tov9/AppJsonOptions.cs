using System.Text.Json;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Transitional helper adapting the app file JSON grammar to <c>System.Text.Json</c> for v8-to-v9
/// rules not yet migrated onto <c>Altinn.Studio.Common</c> domain readers and writers.
/// </summary>
internal static class AppJsonOptions
{
    internal static JsonDocumentOptions Document { get; } =
        new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    internal static JsonReaderOptions Reader { get; } =
        new() { CommentHandling = Document.CommentHandling, AllowTrailingCommas = Document.AllowTrailingCommas };
}
