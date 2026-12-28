using System;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain;

/// <summary>
/// Strict UTF-8 text preserving its exact verbatim characters and UTF-8 BOM metadata.
/// Line endings, BOM presence, and trailing newlines are never silently altered on decode; comparisons that ignore
/// formatting differences are explicit.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record TextContent
{
    private static readonly UTF8Encoding _utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private TextContent(string value, bool hasBom)
    {
        Value = value;
        HasBom = hasBom;
    }

    /// <summary>An empty UTF-8 text value without a BOM.</summary>
    public static TextContent Empty { get; } = new(string.Empty, hasBom: false);

    /// <summary>Exact verbatim text (with any leading UTF-8 byte-order mark represented by <see cref="HasBom"/>).</summary>
    public string Value { get; }

    /// <summary>Whether this text carries a leading UTF-8 BOM (<c>EF BB BF</c>) when encoded.</summary>
    public bool HasBom { get; }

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
    /// Replaces <see cref="Value"/> verbatim while keeping <see cref="HasBom"/>, leaving every line ending in
    /// <paramref name="updatedVerbatimText"/> untouched.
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

    /// <summary>Compares the text ignoring the BOM and treating CRLF and LF as equal.</summary>
    public bool EqualsIgnoringBomAndLineEndings(TextContent other) =>
        SequenceEqualIgnoringCrLf(Value.AsSpan(), other.Value.AsSpan());

    /// <inheritdoc />
    public bool Equals(TextContent? other) =>
        other is not null && HasBom == other.HasBom && string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() =>
        unchecked((StringComparer.Ordinal.GetHashCode(Value) * 397) ^ (HasBom ? 1 : 0));

    /// <summary>Returns a compact summary without dumping the file body.</summary>
    public override string ToString() => $"TextContent {{ Length = {Value.Length}, HasBom = {HasBom} }}";

    private static bool StartsWithBomChar(string text) => text.Length > 0 && text[0] == '\uFEFF';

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

    private static bool SequenceEqualIgnoringCrLf(ReadOnlySpan<char> left, ReadOnlySpan<char> right)
    {
        int i = 0;
        int j = 0;
        while (i < left.Length && j < right.Length)
        {
            char lc = left[i];
            char rc = right[j];
            if (lc == '\r' && i + 1 < left.Length && left[i + 1] == '\n')
            {
                lc = '\n';
                i++;
            }

            if (rc == '\r' && j + 1 < right.Length && right[j + 1] == '\n')
            {
                rc = '\n';
                j++;
            }

            if (lc != rc)
            {
                return false;
            }

            i++;
            j++;
        }

        return i == left.Length && j == right.Length;
    }
}
