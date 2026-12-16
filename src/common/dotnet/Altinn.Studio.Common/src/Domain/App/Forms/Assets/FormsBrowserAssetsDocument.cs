using System;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The external browser assets file (<c>App/config/assets.json</c>) of a forms app as it is written. It knows where
/// things are written and nothing of what they mean: <see cref="V9BrowserAssetsParser"/> gives what v9 reads, and
/// <see cref="V9BrowserAssetsWriter"/> changes it through <see cref="Edit"/>.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class FormsBrowserAssetsDocument : IAppDocument
{
    private readonly JsonObjectFile _file;

    private FormsBrowserAssetsDocument(JsonObjectFile file) => _file = file;

    /// <summary>The text of an empty assets file, to create one from.</summary>
    public static TextContent Empty { get; } = TextContent.From("{}\n");

    /// <summary>The text of the file.</summary>
    public TextContent Content => _file.Content;

    /// <summary>Nothing keeps the document from finding its parts: every part is a property of the file.</summary>
    public ValueList<AppFileProblem> Problems => [];

    internal NanoJsonValue Root => _file.Root;

    /// <summary>Parses the bytes of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        ReadOnlySpan<byte> utf8,
        [NotNullWhen(true)] out FormsBrowserAssetsDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(utf8, out JsonObjectFile? file, out error)
            ? new FormsBrowserAssetsDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Parses the text of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        TextContent content,
        [NotNullWhen(true)] out FormsBrowserAssetsDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(content, out JsonObjectFile? file, out error)
            ? new FormsBrowserAssetsDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Starts a set of changes to the file, for one or more writers.</summary>
    public AppFileEdit Edit() => new(this, Content);

    internal TextRange Range(NanoJsonValue value) => _file.Range(value);
}
