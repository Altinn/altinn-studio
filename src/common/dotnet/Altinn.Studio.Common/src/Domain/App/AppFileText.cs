using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>Strict UTF-8 text decoding and encoding for app files, preserving optional UTF-8 BOM state.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class AppFileText
{
    private static readonly UTF8Encoding _utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly byte[] _bom = [0xEF, 0xBB, 0xBF];

    /// <summary>
    /// Decodes UTF-8 bytes without replacing invalid sequences. Strips one leading UTF-8 BOM when present
    /// and reports <paramref name="hadBom"/> so callers can preserve the original preamble on write.
    /// </summary>
    public static bool TryDecode(ReadOnlySpan<byte> content, out string text, out bool hadBom)
    {
        hadBom = content.Length >= 3 && content[0] == 0xEF && content[1] == 0xBB && content[2] == 0xBF;
        var body = hadBom ? content.Slice(3) : content;
        try
        {
#if NETSTANDARD2_0
            text = _utf8.GetString(body.ToArray());
#else
            text = _utf8.GetString(body);
#endif
            return true;
        }
        catch (DecoderFallbackException)
        {
            text = string.Empty;
            hadBom = false;
            return false;
        }
    }

    /// <inheritdoc cref="TryDecode(ReadOnlySpan{byte}, out string, out bool)" />
    public static bool TryDecode(ReadOnlyMemory<byte> content, out string text, out bool hadBom)
    {
#if NETSTANDARD2_0
        if (MemoryMarshal.TryGetArray(content, out var segment) && segment.Array is { } array)
        {
            hadBom =
                segment.Count >= 3
                && array[segment.Offset] == 0xEF
                && array[segment.Offset + 1] == 0xBB
                && array[segment.Offset + 2] == 0xBF;
            var offset = hadBom ? segment.Offset + 3 : segment.Offset;
            var count = hadBom ? segment.Count - 3 : segment.Count;
            try
            {
                text = _utf8.GetString(array, offset, count);
                return true;
            }
            catch (DecoderFallbackException)
            {
                text = string.Empty;
                hadBom = false;
                return false;
            }
        }
#endif
        return TryDecode(content.Span, out text, out hadBom);
    }

    /// <summary>Decodes strict UTF-8 bytes without stripping any leading BOM.</summary>
    public static bool TryDecodeRaw(ReadOnlyMemory<byte> content, out string text)
    {
        try
        {
#if NETSTANDARD2_0
            text =
                MemoryMarshal.TryGetArray(content, out var segment) && segment.Array is { } array
                    ? _utf8.GetString(array, segment.Offset, segment.Count)
                    : _utf8.GetString(content.ToArray());
#else
            text = _utf8.GetString(content.Span);
#endif
            return true;
        }
        catch (DecoderFallbackException)
        {
            text = string.Empty;
            return false;
        }
    }

    /// <summary>Encodes text as strict UTF-8, optionally prepending a UTF-8 BOM.</summary>
    public static byte[] Encode(string text, bool withBom = false)
    {
        var bytes = _utf8.GetBytes(text);
        if (!withBom)
        {
            return bytes;
        }

        var result = new byte[_bom.Length + bytes.Length];
        _bom.CopyTo(result, 0);
        bytes.CopyTo(result, _bom.Length);
        return result;
    }

    /// <summary>Returns whether <paramref name="content"/> is valid strict UTF-8.</summary>
    public static bool IsValidUtf8(ReadOnlySpan<byte> content)
    {
        try
        {
#if NETSTANDARD2_0
            _ = _utf8.GetCharCount(content.ToArray());
#else
            _ = _utf8.GetCharCount(content);
#endif
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }
}
