using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The changes being made to one file of an app. A document gives it, writers put changes into it, and it gives the
/// file's new text. Several writers can share one, which is how a file moves from what one version of the app library
/// reads to what the next one reads. Everything the writers do not change stays as it is written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class AppFileEdit
{
    private readonly TextContent _content;

    internal AppFileEdit(object document, TextContent content)
    {
        Document = document;
        _content = content;
        Json = new NanoJsonEdit(content.Value);
    }

    // The document the changes are made to, so that a writer can refuse a place in another document.
    internal object Document { get; }

    internal NanoJsonEdit Json { get; }

    /// <summary>The file's text with the changes made. The text it had, when no writer changed anything.</summary>
    public TextContent ToContent()
    {
        if (Json.IsEmpty)
        {
            return _content;
        }

        string updated = Json.Apply();
        using NanoJsonReader reader = AppFileJson.CreateReader();
        return reader.TryRead(updated, out _, out NanoReadError error)
            ? _content.WithText(updated)
            : throw new InvalidOperationException($"The changes did not leave JSON: {error.Message}");
    }
}
