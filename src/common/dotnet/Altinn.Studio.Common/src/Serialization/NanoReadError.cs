using System;
using System.Globalization;
using System.Text;

namespace Altinn.Studio.Common.Serialization;

/// <summary>Why a document could not be read.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum NanoReadErrorKind
{
    /// <summary>No error. The value of a default <see cref="NanoReadError"/>.</summary>
    None,

    /// <summary>The text is not in the format's grammar, in a way that no other kind says.</summary>
    Syntax,

    /// <summary>The document nests deeper than the reader allows.</summary>
    DepthExceeded,

    /// <summary>A mapping has the same key twice, and the reader does not allow that.</summary>
    DuplicateKey,

    /// <summary>A line is indented with a tab, where YAML takes only spaces.</summary>
    TabIndentation,

    /// <summary>A line is indented more or less than its place in the document allows.</summary>
    Indentation,

    /// <summary>A quoted string has no closing quote.</summary>
    UnterminatedString,

    /// <summary>An object, an array, or a YAML mapping or sequence in brackets has no closing bracket.</summary>
    UnterminatedCollection,

    /// <summary>A key has no colon after it.</summary>
    MissingColon,

    /// <summary>After an entry or an item in brackets comes neither a comma nor the closing bracket.</summary>
    MissingSeparator,

    /// <summary>A string has an escape sequence that the format does not have.</summary>
    InvalidEscape,

    /// <summary>A YAML value without quotes has a character that means something else there.</summary>
    NeedsQuotes,

    /// <summary>The text uses a part of YAML that the reader does not read, such as a directive.</summary>
    Unsupported,
}

/// <summary>
/// The first problem a reader found in a document. A reader returns it instead of throwing, since a document
/// that someone wrote by hand being wrong is an expected outcome.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
readonly struct NanoReadError : IEquatable<NanoReadError>
{
    private readonly string? _message;

    internal NanoReadError(NanoReadErrorKind kind, string message, string source, int index, int? endIndex)
    {
        Kind = kind;
        _message = message;
        Index = index;
        EndIndex = endIndex;
        GetPosition(source, index, out int line, out int column);
        Line = line;
        Column = column;
    }

    /// <summary>What kind of problem it is. <see cref="NanoReadErrorKind.None"/> for the error of a read that succeeded.</summary>
    public NanoReadErrorKind Kind { get; }

    /// <summary>What is wrong, without where.</summary>
    public string Message => _message ?? string.Empty;

    /// <summary>The 0-based index of the character the problem is at.</summary>
    public int Index { get; }

    /// <summary>The index after the last character of the problem, when it spans more than a point.</summary>
    public int? EndIndex { get; }

    /// <summary>The 1-based line of <see cref="Index"/>.</summary>
    public int Line { get; }

    /// <summary>The 1-based column of <see cref="Index"/>, counted in UTF-16 code units.</summary>
    public int Column { get; }

    /// <summary>
    /// Whether both have the same <see cref="Kind"/>, <see cref="Message"/>, <see cref="Index"/> and
    /// <see cref="EndIndex"/>. <see cref="Line"/> and <see cref="Column"/> are not compared.
    /// </summary>
    public static bool operator ==(NanoReadError left, NanoReadError right) => left.Equals(right);

    /// <summary>Whether the two differ in what <see cref="Equals(NanoReadError)"/> compares.</summary>
    public static bool operator !=(NanoReadError left, NanoReadError right) => !left.Equals(right);

    /// <summary>
    /// Whether both have the same <see cref="Kind"/>, <see cref="Message"/>, <see cref="Index"/> and
    /// <see cref="EndIndex"/>. <see cref="Line"/> and <see cref="Column"/> are not compared.
    /// </summary>
    public bool Equals(NanoReadError other) =>
        Kind == other.Kind
        && Index == other.Index
        && EndIndex == other.EndIndex
        && string.Equals(Message, other.Message, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is NanoReadError other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        unchecked
        {
            return (((int)Kind * 397) ^ Index) * 397 ^ StringComparer.Ordinal.GetHashCode(Message);
        }
    }

    /// <summary>The message and its line and column.</summary>
    public override string ToString() =>
        $"{Message} (line {Line.ToString(CultureInfo.InvariantCulture)}, column {Column.ToString(CultureInfo.InvariantCulture)})";

    /// <summary>
    /// The message, its index, and the part of <paramref name="source"/> around it with a marker under the problem.
    /// </summary>
    public string Describe(string source)
    {
        SerializationCompat.ThrowIfNull(source, nameof(source));

        int start = Math.Max(0, Math.Min(Index, source.Length));
        var sb = new StringBuilder();
        sb.Append(Message);
        sb.Append(" at index ");
        sb.Append(Index.ToString(CultureInfo.InvariantCulture));
        if (EndIndex is { } end)
        {
            sb.Append(" to ");
            sb.Append(end.ToString(CultureInfo.InvariantCulture));
        }

        sb.AppendLine();

        int firstVisible = Math.Max(0, start - 20);
        int visibleLength = Math.Min(80, source.Length - firstVisible);
        for (int i = firstVisible; i < firstVisible + visibleLength; i++)
        {
            sb.Append(Visible(source[i]));
        }

        sb.AppendLine();
        sb.Append(' ', start - firstVisible);
        sb.Append('^');
        // The marker ends with the excerpt, however far the problem goes on.
        int markEnd = Math.Min(EndIndex ?? start, firstVisible + visibleLength);
        if (markEnd > start + 1)
        {
            sb.Append('~', markEnd - start - 1);
        }

        sb.AppendLine();
        return sb.ToString();
    }

    // One column per character, so the marker lands under the problem.
    private static char Visible(char c)
    {
        if (c == '\n')
        {
            return '\u2424';
        }

        if (c == '\r')
        {
            return '\u240D';
        }

        if (char.IsLetterOrDigit(c) || char.IsPunctuation(c) || char.IsSymbol(c))
        {
            return c;
        }

        return char.IsWhiteSpace(c) ? ' ' : '\uFFFD';
    }

    internal static void GetPosition(string source, int index, out int line, out int column)
    {
        // A byte order mark is not part of the first line.
        int i = source.Length > 0 && source[0] == '\uFEFF' ? 1 : 0;
        int limit = Math.Min(index, source.Length);
        line = 1;
        column = 1;
        while (i < limit)
        {
            char c = source[i++];
            if (c == '\r')
            {
                if (i < limit && source[i] == '\n')
                {
                    i++;
                }

                line++;
                column = 1;
            }
            else if (c == '\n')
            {
                line++;
                column = 1;
            }
            else
            {
                column++;
            }
        }
    }
}
