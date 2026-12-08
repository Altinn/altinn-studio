using System.Text;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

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

    /// <summary>Writes <paramref name="text"/> as UTF-8, with a BOM iff <paramref name="withBom"/>.</summary>
    public static Task Write(string path, string text, bool withBom) => WriteBytes(path, Encode(text, withBom));

    /// <summary><paramref name="text"/> as UTF-8, with a BOM iff <paramref name="withBom"/>.</summary>
    public static byte[] Encode(string text, bool withBom)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return withBom ? [0xEF, 0xBB, 0xBF, .. bytes] : bytes;
    }

    /// <summary>
    /// Replaces what the file holds with <paramref name="bytes"/>. The bytes are written to a file beside it,
    /// which is then moved into its place, so a write that fails leaves the file as it was. The new file has the
    /// mode of the one it replaces, and nothing else of it, such as an access control list.
    /// </summary>
    public static async Task WriteBytes(string path, byte[] bytes)
    {
        // A link stays a link: what it points to is replaced.
        var exists = File.Exists(path);
        var target = exists ? File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path : path;
        if (exists)
        {
            // Moving a file into the place of one that cannot be written works on some systems.
            await using var writable = new FileStream(target, FileMode.Open, FileAccess.Write, FileShare.Read);
        }

        var beside = $"{target}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(beside, bytes);
            if (exists && !OperatingSystem.IsWindows())
                File.SetUnixFileMode(beside, File.GetUnixFileMode(target));
            File.Move(beside, target, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(beside);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The failure that brought us here is the one to report.
            }

            throw;
        }
    }
}
