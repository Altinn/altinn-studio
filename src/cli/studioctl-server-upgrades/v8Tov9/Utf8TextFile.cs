using System.Text;

namespace Altinn.Studio.AppUpgrade.v8Tov9;

/// <summary>
/// Strict UTF-8 decoding/encoding for app files the upgrade rewrites in place, preserving the
/// presence or absence of a byte order mark. Decoding is strict on purpose: a lossy decoder would
/// turn non-UTF-8 content (e.g. a legacy ISO-8859-1 policy) into U+FFFD replacement characters that
/// a rewrite would then silently persist. Callers should catch <see cref="DecoderFallbackException"/>
/// and skip the file with a warning instead.
/// </summary>
internal static class Utf8TextFile
{
    private static readonly UTF8Encoding _strictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true
    );

    /// <summary>
    /// Decodes <paramref name="bytes"/> as UTF-8, returning the text (without BOM) and whether the
    /// content had a UTF-8 BOM. Throws <see cref="DecoderFallbackException"/> when the content is
    /// not valid UTF-8.
    /// </summary>
    public static (string Text, bool HadBom) Decode(byte[] bytes)
    {
        var hadBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var text = hadBom ? _strictUtf8.GetString(bytes, 3, bytes.Length - 3) : _strictUtf8.GetString(bytes);
        return (text, hadBom);
    }

    /// <summary>Use the actual input as the formatting baseline, including any uncommitted changes.</summary>
    public static DocumentEdit ReplaceJson(string path, string updated, string original, bool hadBom)
    {
        // Only normalize CRLF and LF. Unicode line separators may be part of JSON string values.
        var newline = original.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var text = updated.TrimEnd('\r', '\n').Replace("\r\n", "\n", StringComparison.Ordinal);
        if (newline == "\r\n")
            text = text.Replace("\n", newline, StringComparison.Ordinal);
        if (original.EndsWith('\n'))
            text += newline;
        return new DocumentEdit(path, Encode(original, hadBom), Encode(text, hadBom));
    }

    /// <summary>Preserve the original encoding when replacing source. Never commit decoder fallback characters.</summary>
    public static DocumentEdit ReplaceSource(string path, byte[] original, string updated)
    {
        try
        {
            _strictUtf8.GetCharCount(original);
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException($"Save {path} as UTF-8 before upgrading.", exception);
        }
        return new DocumentEdit(path, original, Encode(updated, original.AsSpan().StartsWith(Encoding.UTF8.Preamble)));
    }

    private static byte[] Encode(string text, bool withBom)
    {
        var bytes = _strictUtf8.GetBytes(text);
        return withBom ? [.. Encoding.UTF8.Preamble, .. bytes] : bytes;
    }

    public static void Write(string path, string text, bool withBom, CandidateWriter edits = default) =>
        edits.Write(path, Encode(text, withBom));
}
