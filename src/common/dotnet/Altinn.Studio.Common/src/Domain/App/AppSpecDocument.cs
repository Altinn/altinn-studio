using System;
using System.Diagnostics.CodeAnalysis;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// <c>deployment/app.yaml</c> as it is written, with the spec it gives or the problems that keep it from giving one.
/// <see cref="AppSpecWriter"/> writes it.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class AppSpecDocument : IAppDocument
{
    private AppSpecDocument(TextContent content, AppSpecFile.Present file)
    {
        Content = content;
        File = file;
    }

    /// <summary>The text of the file.</summary>
    public TextContent Content { get; }

    /// <summary>The spec the file gives, or its problems.</summary>
    public AppSpecFile.Present File { get; }

    /// <summary>
    /// None: the file is read as a whole, and <see cref="File"/> has what keeps it from being valid.
    /// </summary>
    public ValueList<AppFileProblem> Problems { get; } = [];

    /// <summary>Parses the bytes of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        ReadOnlySpan<byte> utf8,
        [NotNullWhen(true)] out AppSpecDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        if (!TextContent.TryDecode(utf8, out TextContent? content))
        {
            document = null;
            error = new AppFileError.NotUtf8();
            return false;
        }

        document = new AppSpecDocument(content, AppSpecParser.Read(content.Value));
        error = null;
        return true;
    }

    /// <summary>Starts a set of changes to the file.</summary>
    public AppFileEdit Edit() => new(this, Content, new TextSourceEdit(Content.Value));
}
