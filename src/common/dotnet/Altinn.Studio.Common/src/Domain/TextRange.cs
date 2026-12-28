namespace Altinn.Studio.Common.Domain;

/// <summary>A place in a text, as an editor shows it.</summary>
/// <param name="Line">The line, from 1.</param>
/// <param name="Column">The column, from 1, counted in UTF-16 code units.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
readonly record struct TextPosition(int Line, int Column);

/// <summary>A part of a text.</summary>
/// <param name="Start">The place of its first character.</param>
/// <param name="End">The place after its last character, which is <paramref name="Start"/> for a point.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
readonly record struct TextRange(TextPosition Start, TextPosition End);
