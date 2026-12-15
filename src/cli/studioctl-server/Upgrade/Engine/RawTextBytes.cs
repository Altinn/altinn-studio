using System.Text;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// Low-level UTF-8 byte-offset and legacy-encoding helpers for migrations that scan raw byte spans (such as
/// <see cref="System.Text.Json.Utf8JsonReader"/>) or inspect non-UTF-8 source files without reaching for
/// <see cref="Encoding"/> directly.
/// </summary>
internal static class RawTextBytes
{
    private static readonly UTF8Encoding _strictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true
    );
    private static readonly UTF8Encoding _lossyUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: false
    );

    internal static ReadOnlySpan<byte> StripBom(ReadOnlySpan<byte> bytes) =>
        bytes.StartsWith(Encoding.UTF8.Preamble) ? bytes[Encoding.UTF8.Preamble.Length..] : bytes;

    internal static ReadOnlyMemory<byte> StripBom(ReadOnlyMemory<byte> bytes) =>
        bytes.Span.StartsWith(Encoding.UTF8.Preamble) ? bytes[Encoding.UTF8.Preamble.Length..] : bytes;

    internal static int BomLength(ReadOnlySpan<byte> bytes) =>
        bytes.StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;

    internal static byte[] Utf8Bytes(string text) => TextContent.From(text).Encode();

    internal static string Utf8String(ReadOnlySpan<byte> bytes) => _strictUtf8.GetString(bytes);

    internal static int Utf8CharCount(ReadOnlySpan<byte> bytes) => _strictUtf8.GetCharCount(bytes);

    internal static string DecodeLossyUtf8(ReadOnlySpan<byte> bytes) => _lossyUtf8.GetString(bytes);

    internal static string DecodeLatin1(ReadOnlySpan<byte> bytes) => Encoding.Latin1.GetString(bytes);
}
