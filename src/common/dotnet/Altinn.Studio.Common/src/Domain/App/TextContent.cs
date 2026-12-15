using System;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Threading;
using Altinn.Studio.Common.Serialization;
#if !NETSTANDARD2_0
using System.Text.Unicode;
#endif

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Strict UTF-8 text preserving its exact verbatim characters and UTF-8 BOM metadata.
/// Line endings, BOM presence, and trailing newlines are never silently altered on decode; transformations and
/// formatting-insensitive comparisons are explicit.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record TextContent
{
    private const byte AnalyzedFlag = 0x01;
    private const byte DominantCrLfFlag = 0x08;
    private const byte TrailingNewlineFlag = 0x10;

    private static readonly UTF8Encoding _utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private byte _analysis;

    private TextContent(string value, bool hasBom, byte analysis = 0)
    {
        Value = value;
        HasBom = hasBom;
        _analysis = analysis;
    }

    /// <summary>An empty UTF-8 text value without a BOM.</summary>
    public static TextContent Empty { get; } = new(string.Empty, hasBom: false, AnalyzedFlag);

    /// <summary>Exact verbatim text (with any leading UTF-8 byte-order mark represented by <see cref="HasBom"/>).</summary>
    public string Value { get; }

    /// <summary>Whether this text carries a leading UTF-8 BOM (<c>EF BB BF</c>) when encoded.</summary>
    public bool HasBom { get; }

    /// <summary>The line-ending pattern actually observed in <see cref="Value"/>.</summary>
    public ObservedLineEnding LineEndings => (ObservedLineEnding)((EnsureAnalyzed() >> 1) & 0x03);

    /// <summary>
    /// The dominant concrete line ending observed in <see cref="Value"/> (<see cref="LineEnding.CrLf"/> when
    /// <c>\r\n</c> outnumbers <c>\n</c>, otherwise <see cref="LineEnding.Lf"/>).
    /// </summary>
    public LineEnding DominantLineEnding =>
        (EnsureAnalyzed() & DominantCrLfFlag) != 0 ? LineEnding.CrLf : LineEnding.Lf;

    /// <summary>Whether <see cref="Value"/> ends with a trailing newline (<c>\n</c> or <c>\r\n</c>).</summary>
    public bool HasTrailingNewline => (EnsureAnalyzed() & TrailingNewlineFlag) != 0;

    /// <summary>
    /// Concrete <see cref="TextFormat"/> derived from <see cref="HasBom"/>, <see cref="DominantLineEnding"/>, and
    /// <see cref="HasTrailingNewline"/> (defaulting <see cref="TextFormat.HasTrailingNewline"/> to <c>true</c> for
    /// empty text so populating an empty file adds a trailing newline).
    /// </summary>
    public TextFormat Format => new(HasBom, DominantLineEnding, Value.Length == 0 || HasTrailingNewline);

    /// <summary>
    /// Decodes strict UTF-8 bytes into a verbatim <see cref="TextContent"/> without altering line endings, returning
    /// <c>false</c> when the bytes are not valid UTF-8.
    /// </summary>
    public static bool TryDecode(ReadOnlySpan<byte> bytes, [NotNullWhen(true)] out TextContent? content)
    {
        bool hadBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        ReadOnlySpan<byte> body = hadBom ? bytes.Slice(3) : bytes;
        try
        {
#if NETSTANDARD2_0
            string verbatim = body.Length == 0 ? string.Empty : _utf8.GetString(body.ToArray());
#else
            string verbatim = body.Length == 0 ? string.Empty : _utf8.GetString(body);
#endif
            content = verbatim.Length == 0 && !hadBom ? Empty : new TextContent(verbatim, hadBom);
            return true;
        }
        catch (DecoderFallbackException)
        {
            content = null;
            return false;
        }
    }

    /// <summary>Returns whether <paramref name="bytes"/> is valid strict UTF-8.</summary>
    public static bool IsValidUtf8(ReadOnlySpan<byte> bytes)
    {
#if NETSTANDARD2_0
        try
        {
            _ = _utf8.GetCharCount(bytes.ToArray());
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
#else
        return Utf8.IsValid(bytes);
#endif
    }

    /// <summary>
    /// Wraps <paramref name="verbatimText"/> losslessly without altering its line endings, throwing
    /// <see cref="ArgumentException"/> when <paramref name="verbatimText"/> contains unpaired UTF-16 surrogates or
    /// starts with <c>'\uFEFF'</c> while <paramref name="hasBom"/> is <c>false</c>.
    /// </summary>
    public static TextContent From(string verbatimText, bool hasBom = false)
    {
        SerializationCompat.ThrowIfNull(verbatimText, nameof(verbatimText));
        ValidateVerbatimText(verbatimText, hasBom, nameof(verbatimText));
        return verbatimText.Length == 0 && !hasBom ? Empty : new TextContent(verbatimText, hasBom);
    }

    /// <summary>
    /// Tries to wrap <paramref name="verbatimText"/> losslessly as UTF-8 text without a BOM, returning <c>false</c>
    /// when <paramref name="verbatimText"/> is <c>null</c>, contains unpaired UTF-16 surrogates, or starts with
    /// <c>'\uFEFF'</c>.
    /// </summary>
    public static bool TryFrom(string? verbatimText, [NotNullWhen(true)] out TextContent? content) =>
        TryFrom(verbatimText, hasBom: false, out content);

    /// <summary>
    /// Tries to wrap <paramref name="verbatimText"/> losslessly without altering its line endings, returning
    /// <c>false</c> when <paramref name="verbatimText"/> is <c>null</c>, contains unpaired UTF-16 surrogates, or starts
    /// with <c>'\uFEFF'</c> while <paramref name="hasBom"/> is <c>false</c>.
    /// </summary>
    public static bool TryFrom(string? verbatimText, bool hasBom, [NotNullWhen(true)] out TextContent? content)
    {
        if (verbatimText is null || !IsValidVerbatimText(verbatimText, hasBom))
        {
            content = null;
            return false;
        }

        content = verbatimText.Length == 0 && !hasBom ? Empty : new TextContent(verbatimText, hasBom);
        return true;
    }

    /// <summary>Formats <paramref name="text"/> explicitly into <paramref name="format"/>.</summary>
    public static TextContent Create(string text, TextFormat format) => From(text, format.HasBom).WithFormat(format);

    /// <summary>
    /// Replaces <see cref="Value"/> verbatim while keeping <see cref="HasBom"/>, leaving every line ending in
    /// <paramref name="updatedVerbatimText"/> untouched. Throws <see cref="ArgumentException"/> when
    /// <paramref name="updatedVerbatimText"/> contains unpaired UTF-16 surrogates or starts with <c>'\uFEFF'</c>
    /// while <see cref="HasBom"/> is <c>false</c>.
    /// </summary>
    public TextContent WithText(string updatedVerbatimText)
    {
        SerializationCompat.ThrowIfNull(updatedVerbatimText, nameof(updatedVerbatimText));
        if (string.Equals(updatedVerbatimText, Value, StringComparison.Ordinal))
        {
            return this;
        }

        ValidateVerbatimText(updatedVerbatimText, HasBom, nameof(updatedVerbatimText));
        return updatedVerbatimText.Length == 0 && !HasBom ? Empty : new TextContent(updatedVerbatimText, HasBom);
    }

    /// <summary>
    /// Tries to replace <see cref="Value"/> verbatim while keeping <see cref="HasBom"/>, returning <c>false</c> when
    /// <paramref name="updatedVerbatimText"/> is <c>null</c>, contains unpaired UTF-16 surrogates, or starts with
    /// <c>'\uFEFF'</c> while <see cref="HasBom"/> is <c>false</c>.
    /// </summary>
    public bool TryWithText(string? updatedVerbatimText, [NotNullWhen(true)] out TextContent? updated)
    {
        if (updatedVerbatimText is null)
        {
            updated = null;
            return false;
        }

        if (string.Equals(updatedVerbatimText, Value, StringComparison.Ordinal))
        {
            updated = this;
            return true;
        }

        if (!IsValidVerbatimText(updatedVerbatimText, HasBom))
        {
            updated = null;
            return false;
        }

        updated = updatedVerbatimText.Length == 0 && !HasBom ? Empty : new TextContent(updatedVerbatimText, HasBom);
        return true;
    }

    /// <summary>
    /// Explicitly sets whether this text carries a UTF-8 BOM. Throws <see cref="InvalidOperationException"/> when
    /// clearing the BOM on text whose <see cref="Value"/> starts with <c>'\uFEFF'</c>.
    /// </summary>
    public TextContent WithBom(bool hasBom)
    {
        if (hasBom == HasBom)
        {
            return this;
        }

        if (!hasBom && StartsWithBomChar(Value))
        {
            throw new InvalidOperationException(
                "Cannot remove the UTF-8 BOM when the text body begins with U+FEFF because re-encoding would still begin with a UTF-8 BOM."
            );
        }

        return Value.Length == 0 && !hasBom ? Empty : new TextContent(Value, hasBom, Volatile.Read(ref _analysis));
    }

    /// <summary>
    /// Explicitly converts <c>\r\n</c> and <c>\n</c> line endings to <paramref name="lineEnding"/>. Leaves Unicode
    /// line separators such as <c>\u2028</c> and <c>\u2029</c> intact because they can appear inside JSON strings.
    /// </summary>
    public TextContent WithLineEnding(LineEnding lineEnding)
    {
        if (MatchesLineEnding(lineEnding))
        {
            return this;
        }

        string converted = ConvertLineEndings(Value, lineEnding);
        return new TextContent(converted, HasBom);
    }

    /// <summary>
    /// Explicitly ensures non-empty text either ends with a single trailing newline (using
    /// <see cref="TextFormat.NewLine"/>) or omits it. Empty text remains empty.
    /// </summary>
    public TextContent WithTrailingNewline(bool hasTrailingNewline)
    {
        if (Value.Length == 0 || HasTrailingNewline == hasTrailingNewline)
        {
            return this;
        }

        string updated = ApplyTrailingNewline(Value, hasTrailingNewline, Format.NewLine);
        return updated.Length == 0 && !HasBom ? Empty : new TextContent(updated, HasBom);
    }

    /// <summary>
    /// Explicitly applies <paramref name="format"/> (<see cref="TextFormat.LineEnding"/>,
    /// <see cref="TextFormat.HasTrailingNewline"/>, and <see cref="TextFormat.HasBom"/>). Throws
    /// <see cref="InvalidOperationException"/> when clearing the BOM on text whose <see cref="Value"/> starts with
    /// <c>'\uFEFF'</c>.
    /// </summary>
    public TextContent WithFormat(TextFormat format)
    {
        if (!format.HasBom && StartsWithBomChar(Value))
        {
            throw new InvalidOperationException(
                "Cannot remove the UTF-8 BOM when the text body begins with U+FEFF because re-encoding would still begin with a UTF-8 BOM."
            );
        }

        string converted = MatchesLineEnding(format.LineEnding) ? Value : ConvertLineEndings(Value, format.LineEnding);
        string updated = ApplyTrailingNewline(converted, format.HasTrailingNewline, format.NewLine);
        if (format.HasBom == HasBom && string.Equals(updated, Value, StringComparison.Ordinal))
        {
            return this;
        }

        return updated.Length == 0 && !format.HasBom ? Empty : new TextContent(updated, format.HasBom);
    }

    /// <summary>
    /// Encodes <see cref="Value"/> verbatim as strict UTF-8 bytes in a single allocation, prepending a UTF-8 BOM iff
    /// <see cref="HasBom"/>.
    /// </summary>
    public byte[] Encode()
    {
        int byteCount = _utf8.GetByteCount(Value);
        if (byteCount == 0 && !HasBom)
        {
            return [];
        }

        int preamble = HasBom ? 3 : 0;
        byte[] result = new byte[preamble + byteCount];
        if (HasBom)
        {
            result[0] = 0xEF;
            result[1] = 0xBB;
            result[2] = 0xBF;
        }

        if (byteCount > 0)
        {
            _utf8.GetBytes(Value, 0, Value.Length, result, preamble);
        }

        return result;
    }

    /// <summary>Compares this value with <paramref name="other"/> using explicit <paramref name="options"/>.</summary>
    public bool Equals(TextContent? other, TextComparisonOptions options)
    {
        if (other is null)
        {
            return false;
        }

        if (options == TextComparisonOptions.None)
        {
            return Equals(other);
        }

        if ((options & TextComparisonOptions.IgnoreBom) == 0 && HasBom != other.HasBom)
        {
            return false;
        }

        ReadOnlySpan<char> left = Value.AsSpan();
        ReadOnlySpan<char> right = other.Value.AsSpan();

        if ((options & TextComparisonOptions.IgnoreTrailingNewline) != 0)
        {
            if (left.IsEmpty != right.IsEmpty)
            {
                return false;
            }

            left = TrimOneTrailingNewline(left);
            right = TrimOneTrailingNewline(right);
        }

        return (options & TextComparisonOptions.IgnoreLineEndings) != 0
            ? SequenceEqualIgnoringCrLf(left, right)
            : left.SequenceEqual(right);
    }

    /// <inheritdoc />
    public bool Equals(TextContent? other) =>
        other is not null && HasBom == other.HasBom && string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() =>
        unchecked((StringComparer.Ordinal.GetHashCode(Value) * 397) ^ (HasBom ? 1 : 0));

    private byte EnsureAnalyzed()
    {
        byte flags = Volatile.Read(ref _analysis);
        if (flags != 0)
        {
            return flags;
        }

        int lfCount = 0;
        int crlfCount = 0;
        for (int i = 0; i < Value.Length; i++)
        {
            if (Value[i] != '\n')
            {
                continue;
            }

            if (i > 0 && Value[i - 1] == '\r')
            {
                crlfCount++;
            }
            else
            {
                lfCount++;
            }
        }

        ObservedLineEnding observed = (crlfCount, lfCount) switch
        {
            (0, 0) => ObservedLineEnding.None,
            (0, > 0) => ObservedLineEnding.Lf,
            (> 0, 0) => ObservedLineEnding.CrLf,
            _ => ObservedLineEnding.Mixed,
        };

        byte computed = (byte)(AnalyzedFlag | ((int)observed << 1));
        if (crlfCount > lfCount)
        {
            computed |= DominantCrLfFlag;
        }

        if (Value.Length > 0 && Value[Value.Length - 1] == '\n')
        {
            computed |= TrailingNewlineFlag;
        }

        Volatile.Write(ref _analysis, computed);
        return computed;
    }

    private bool MatchesLineEnding(LineEnding lineEnding)
    {
        ObservedLineEnding observed = LineEndings;
        return (lineEnding == LineEnding.Lf && observed is ObservedLineEnding.None or ObservedLineEnding.Lf)
            || (lineEnding == LineEnding.CrLf && observed is ObservedLineEnding.None or ObservedLineEnding.CrLf);
    }

    private static bool StartsWithBomChar(string text) => text.Length > 0 && text[0] == '\uFEFF';

    private static bool IsValidVerbatimText(string text, bool hasBom) =>
        (hasBom || !StartsWithBomChar(text)) && IsWellFormedUtf16(text.AsSpan());

    private static void ValidateVerbatimText(string text, bool hasBom, string paramName)
    {
        if (!hasBom && StartsWithBomChar(text))
        {
            throw new ArgumentException(
                "Text without a BOM cannot start with U+FEFF; set hasBom: true to represent a leading UTF-8 BOM.",
                paramName
            );
        }

        if (!IsWellFormedUtf16(text.AsSpan()))
        {
            throw new ArgumentException(
                "Text contains unpaired UTF-16 surrogates and cannot be encoded as strict UTF-8.",
                paramName
            );
        }
    }

    private static bool IsWellFormedUtf16(ReadOnlySpan<char> chars)
    {
        for (int i = 0; i < chars.Length; i++)
        {
            char c = chars[i];
            if (!char.IsSurrogate(c))
            {
                continue;
            }

            if (!char.IsHighSurrogate(c) || i + 1 >= chars.Length || !char.IsLowSurrogate(chars[i + 1]))
            {
                return false;
            }

            i++;
        }

        return true;
    }

    private static string ConvertLineEndings(string text, LineEnding target)
    {
#if NETSTANDARD2_0
        string lf = text.Replace("\r\n", "\n");
        return target == LineEnding.CrLf ? lf.Replace("\n", "\r\n") : lf;
#else
        string lf = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        return target == LineEnding.CrLf ? lf.Replace("\n", "\r\n", StringComparison.Ordinal) : lf;
#endif
    }

    private static string ApplyTrailingNewline(string text, bool hasTrailingNewline, string newLine)
    {
        if (text.Length == 0)
        {
            return text;
        }

        bool endsWithLf = text[text.Length - 1] == '\n';
        if (hasTrailingNewline)
        {
            return endsWithLf ? text : text + newLine;
        }

        if (!endsWithLf)
        {
            return text;
        }

        int trimLength = text.Length >= 2 && text[text.Length - 2] == '\r' ? 2 : 1;
        return text.Substring(0, text.Length - trimLength);
    }

    private static ReadOnlySpan<char> TrimOneTrailingNewline(ReadOnlySpan<char> text)
    {
        if (text.Length == 0 || text[text.Length - 1] != '\n')
        {
            return text;
        }

        int trimLength = text.Length >= 2 && text[text.Length - 2] == '\r' ? 2 : 1;
        return text.Slice(0, text.Length - trimLength);
    }

    private static bool SequenceEqualIgnoringCrLf(ReadOnlySpan<char> left, ReadOnlySpan<char> right)
    {
        int i = 0;
        int j = 0;
        while (i < left.Length && j < right.Length)
        {
            char leftChar = left[i++];
            if (leftChar == '\r' && i < left.Length && left[i] == '\n')
            {
                leftChar = '\n';
                i++;
            }

            char rightChar = right[j++];
            if (rightChar == '\r' && j < right.Length && right[j] == '\n')
            {
                rightChar = '\n';
                j++;
            }

            if (leftChar != rightChar)
            {
                return false;
            }
        }

        return i == left.Length && j == right.Length;
    }
}
