using System.Text.Json;

namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9;

/// <summary>
/// Adapts the app file grammar to System.Text.Json for rules still using its document or token APIs.
/// A later pass over the same metadata must accept the same comments and trailing commas.
/// </summary>
internal static class AppFileJson
{
    internal static JsonDocumentOptions Document { get; } =
        new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    internal static JsonReaderOptions Reader { get; } =
        new() { CommentHandling = Document.CommentHandling, AllowTrailingCommas = Document.AllowTrailingCommas };
}
