using System;

namespace Altinn.Studio.Common.Domain;

/// <summary>A concrete line-ending sequence that can be emitted in text files.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum LineEnding
{
    /// <summary>Unix line feed (<c>\n</c>).</summary>
    Lf,

    /// <summary>Windows carriage return and line feed (<c>\r\n</c>).</summary>
    CrLf,
}

/// <summary>The line-ending pattern actually observed in a <see cref="TextContent"/> value.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum ObservedLineEnding
{
    /// <summary>No <c>\n</c> or <c>\r\n</c> line endings were observed (empty or single-line text).</summary>
    None,

    /// <summary>Only <c>\n</c> line endings were observed.</summary>
    Lf,

    /// <summary>Only <c>\r\n</c> line endings were observed.</summary>
    CrLf,

    /// <summary>Both <c>\n</c> and <c>\r\n</c> line endings were observed.</summary>
    Mixed,
}

/// <summary>Controls which wire-level formatting differences are ignored when comparing <see cref="TextContent"/>.</summary>
[Flags]
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum TextComparisonOptions
{
    /// <summary>Require exact UTF-8 BOM, line endings, and trailing newline.</summary>
    None = 0,

    /// <summary>Ignore UTF-8 BOM differences.</summary>
    IgnoreBom = 1 << 0,

    /// <summary>
    /// Treat <c>\r\n</c> and <c>\n</c> as equivalent while keeping Unicode separators such as <c>\u2028</c> and
    /// <c>\u2029</c> exact.
    /// </summary>
    IgnoreLineEndings = 1 << 1,

    /// <summary>Ignore a single trailing newline difference on non-empty text.</summary>
    IgnoreTrailingNewline = 1 << 2,

    /// <summary>Ignore UTF-8 BOM and <c>\r\n</c> vs. <c>\n</c> differences.</summary>
    IgnoreBomAndLineEndings = IgnoreBom | IgnoreLineEndings,

    /// <summary>Ignore UTF-8 BOM, <c>\r\n</c> vs. <c>\n</c>, and a single trailing newline difference.</summary>
    IgnoreFormatting = IgnoreBom | IgnoreLineEndings | IgnoreTrailingNewline,
}

/// <summary>
/// Observed or target UTF-8 text formatting metadata (BOM presence, line ending, and trailing newline).
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
readonly record struct TextFormat
{
    /// <summary>Default format for newly generated files: UTF-8 without BOM, LF line endings, trailing newline.</summary>
    public static TextFormat Default { get; } =
        new()
        {
            HasBom = false,
            LineEnding = LineEnding.Lf,
            HasTrailingNewline = true,
        };

    /// <summary>Whether the text carries a leading UTF-8 BOM (<c>EF BB BF</c>).</summary>
    public bool HasBom { get; init; }

    /// <summary>The concrete line-ending sequence (<see cref="LineEnding.Lf"/> or <see cref="LineEnding.CrLf"/>).</summary>
    public LineEnding LineEnding { get; init; }

    /// <summary>Whether non-empty text ends with a trailing newline.</summary>
    public bool HasTrailingNewline { get; init; }

    /// <summary>The concrete line-ending string for <see cref="LineEnding"/> (<c>"\r\n"</c> or <c>"\n"</c>).</summary>
    public string NewLine => LineEnding == LineEnding.CrLf ? "\r\n" : "\n";
}
