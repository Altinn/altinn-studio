using System;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The settings of a folder of pages of a forms app as they are written, in <c>App/ui/{folder}/Settings.json</c>, and
/// of all of them in <c>App/ui/Settings.json</c>. It knows where things are written and nothing of what they mean: the
/// parser of a version gives what that version reads, and the writer of a version changes it through
/// <see cref="Edit"/>.
/// </summary>
/// <remarks>
/// The app library and the app frontend both read the file. The app library ignores case in a name.
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class FormsUiSettingsDocument : IAppDocument
{
    private readonly JsonObjectFile _file;

    private FormsUiSettingsDocument(JsonObjectFile file) => _file = file;

    /// <summary>The text of a file with no settings, to create one from.</summary>
    public static TextContent Empty { get; } = TextContent.From("{}\n");

    /// <summary>The text of the file.</summary>
    public TextContent Content => _file.Content;

    /// <summary>Nothing keeps the document from finding its parts: every part is a property of the file.</summary>
    public ValueList<AppFileProblem> Problems => [];

    // The file as an object.
    internal NanoJsonValue Root => _file.Root;

    /// <summary>Parses the bytes of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        ReadOnlySpan<byte> utf8,
        [NotNullWhen(true)] out FormsUiSettingsDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(utf8, out JsonObjectFile? file, out error)
            ? new FormsUiSettingsDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Parses the text of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        TextContent content,
        [NotNullWhen(true)] out FormsUiSettingsDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(content, out JsonObjectFile? file, out error)
            ? new FormsUiSettingsDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Starts a set of changes to the file, for one or more writers.</summary>
    public AppFileEdit Edit() => new(this, Content);

    // Where a value is written. A parser asks when it has a problem to report.
    internal TextRange Range(NanoJsonValue value) => _file.Range(value);
}
