using System.Security.Cryptography;

namespace Altinn.App.Core.Features.Signing.Helpers;

/// <summary>
/// The hash a sign document holds for each data element it signs.
/// </summary>
/// <remarks>This mirrors how altinn-storage formats the hash when it creates the sign document, and must stay in sync.</remarks>
internal static class SignatureHashHelper
{
    /// <summary>
    /// The SHA-256 hash of the data, as lowercase hexadecimal without delimiters.
    /// </summary>
    internal static async Task<string> ComputeHash(Stream data) => Format(await SHA256.HashDataAsync(data));

    /// <inheritdoc cref="ComputeHash(Stream)"/>
    internal static string ComputeHash(ReadOnlySpan<byte> data) => Format(SHA256.HashData(data));

    private static string Format(byte[] digest) => Convert.ToHexString(digest).ToLowerInvariant();
}
