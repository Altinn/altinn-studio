using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Altinn.Studio.Common.Domain.App;

internal static class AppFileText
{
    private static readonly UTF8Encoding _utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // A reader decides whether to accept a BOM. An edit may need to preserve it and every original byte offset.
    internal static string Decode(ReadOnlyMemory<byte> content) =>
        MemoryMarshal.TryGetArray(content, out var segment) && segment.Array is { } array
            ? _utf8.GetString(array, segment.Offset, segment.Count)
            : _utf8.GetString(content.ToArray());

    internal static byte[] Encode(string text) => _utf8.GetBytes(text);
}
