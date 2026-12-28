using System;
using System.Diagnostics.CodeAnalysis;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>The Razor page that loads the app frontend from the CDN.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class FormsIndexDocument : IAppDocument
{
    private FormsIndexDocument(TextContent content) => Content = content;

    /// <inheritdoc />
    public TextContent Content { get; }

    /// <inheritdoc />
    public ValueList<AppFileProblem> Problems => [];

    /// <summary>Reads the page as UTF-8, including its original line endings.</summary>
    public static bool TryParse(
        ReadOnlySpan<byte> utf8,
        [NotNullWhen(true)] out FormsIndexDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        if (TextContent.TryDecode(utf8, out var content))
        {
            document = new FormsIndexDocument(content);
            error = null;
            return true;
        }
        document = null;
        error = new AppFileError.NotUtf8();
        return false;
    }

    /// <inheritdoc />
    public AppFileEdit Edit() => new(this, Content, new TextSourceEdit(Content.Value));
}

/// <summary>A reference in the frontend template, with its position in the page.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class IndexAsset
{
    internal IndexAsset(FormsIndexDocument document, int start, int end, int line, IndexAssetKind kind)
    {
        Document = document;
        Start = start;
        End = end;
        Line = line;
        Kind = kind;
    }

    internal FormsIndexDocument Document { get; }
    internal int Start { get; }
    internal int End { get; }

    /// <summary>The line of the reference, from one.</summary>
    public int Line { get; }

    /// <summary>What the page loads here.</summary>
    public IndexAssetKind Kind { get; }
}

/// <summary>The assets in a frontend template.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum IndexAssetKind
{
    /// <summary>The frontend stylesheet.</summary>
    Stylesheet,

    /// <summary>The frontend script.</summary>
    Script,

    /// <summary>Separate fonts, icons and their section headings in frontend 3.</summary>
    ThirdParty,
}
