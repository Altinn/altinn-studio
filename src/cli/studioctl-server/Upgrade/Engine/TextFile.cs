using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// Zero-copy view of a workspace <see cref="AppFile"/> decoded as strict UTF-8 <see cref="TextContent"/>.
/// Holds a reference to the original <see cref="AppFile"/> for revision-checked <see cref="WorkspaceEdit"/>s
/// without duplicating its byte array.
/// </summary>
internal sealed record TextFile(AppFile File, TextContent Content)
{
    internal AppPath Path => File.Path;
    internal string Text => Content.Value;
    internal TextFormat Format => Content.Format;

    internal UpgradeEvidence Evidence(int line = 0, string symbol = "") => File.Evidence(line, symbol);

    /// <summary>
    /// Proposes a replacement when <paramref name="updated"/> differs from <see cref="Content"/> according to
    /// <paramref name="ignoreIfEqual"/>, or returns <c>null</c> when unchanged.
    /// </summary>
    internal WorkspaceEdit.WriteFile? Replace(
        TextContent updated,
        TextComparisonOptions ignoreIfEqual = TextComparisonOptions.None,
        Func<ReadOnlySpan<byte>, bool>? acceptsLaterRevision = null
    ) => Content.Equals(updated, ignoreIfEqual) ? null : File.Replace(updated.Encode(), acceptsLaterRevision);

    /// <summary>
    /// Proposes a surgical verbatim replacement keeping <see cref="TextContent.HasBom"/> and every untouched line
    /// ending, or returns <c>null</c> when <paramref name="updatedVerbatimText"/> equals <see cref="Text"/>.
    /// </summary>
    internal WorkspaceEdit.WriteFile? ReplaceVerbatim(
        string updatedVerbatimText,
        Func<ReadOnlySpan<byte>, bool>? acceptsLaterRevision = null
    ) => Replace(Content.WithText(updatedVerbatimText), acceptsLaterRevision: acceptsLaterRevision);

    /// <summary>
    /// Proposes a replacement for newly serialized text while preserving the file's original BOM, dominant line
    /// ending, and trailing newline, or returns <c>null</c> when logical content is unchanged.
    /// </summary>
    internal WorkspaceEdit.WriteFile? ReplacePreservingFormat(
        string updatedText,
        Func<ReadOnlySpan<byte>, bool>? acceptsLaterRevision = null
    ) => Replace(TextContent.Create(updatedText, Format), TextComparisonOptions.Formatting, acceptsLaterRevision);

    /// <summary>
    /// Preserves JSON token spacing relative to <see cref="Text"/> while restoring the file's original BOM, dominant
    /// line ending, and trailing newline. Returns <c>null</c> when logical content is unchanged.
    /// </summary>
    internal WorkspaceEdit.WriteFile? ReplaceJson(
        string updatedJson,
        Func<ReadOnlySpan<byte>, bool>? acceptsLaterRevision = null
    )
    {
        var originalBody = Content.WithLineEnding(LineEnding.Lf).WithTrailingNewline(false).Value;
        var updatedBody = TextContent.From(updatedJson).WithLineEnding(LineEnding.Lf).WithTrailingNewline(false).Value;
        var preserved = JsonFormatting.Preserve(originalBody, updatedBody);
        return ReplacePreservingFormat(preserved, acceptsLaterRevision);
    }

    internal WorkspaceEdit.DeleteFile Delete() => File.Delete();

    /// <summary>
    /// Returns whether two file payloads are equivalent: exact byte match (covers binary files) or both strict UTF-8
    /// with equal logical text content (ignoring BOM and CRLF vs LF differences).
    /// </summary>
    internal static bool IsEquivalentContent(ReadOnlySpan<byte> existing, ReadOnlySpan<byte> expected)
    {
        if (existing.SequenceEqual(expected))
            return true;
        return TextContent.TryDecode(existing, out var existingText)
            && TextContent.TryDecode(expected, out var expectedText)
            && existingText.Equals(expectedText, TextComparisonOptions.Content);
    }
}
