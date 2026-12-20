using System.Text;
using System.Xml;
using Altinn.App.Clients.Fiks.Exceptions;

namespace Altinn.App.Clients.Fiks.Extensions;

internal static class StringExtensions
{
    /// <summary>
    /// Converts a text string to a URL safe base64 encoded string.
    /// </summary>
    public static string ToUrlSafeBase64(this string plainText)
    {
        ArgumentNullException.ThrowIfNull(plainText);

        // Convert to standard Base64 string.
        var plainTextBytes = Encoding.UTF8.GetBytes(plainText);
        var base64 = Convert.ToBase64String(plainTextBytes);

        // Make the string URL safe.
        base64 = base64.Replace('+', '-').Replace('/', '_').TrimEnd('=');
        return base64;
    }

    /// <summary>
    /// Converts a URL safe base64 encoded string back to a text string.
    /// </summary>
    public static string FromUrlSafeBase64(this string base64Encoded)
    {
        ArgumentNullException.ThrowIfNull(base64Encoded);

        // Convert the URL safe string back to a standard Base64 format.
        base64Encoded = base64Encoded.Replace('-', '+').Replace('_', '/');

        // Calculate the number of padding characters needed.
        int padding = 4 - (base64Encoded.Length % 4);
        if (padding != 4)
        {
            base64Encoded = base64Encoded.PadRight(base64Encoded.Length + padding, '=');
        }

        var base64EncodedBytes = Convert.FromBase64String(base64Encoded);
        return Encoding.UTF8.GetString(base64EncodedBytes);
    }

    /// <summary>
    /// Ensures that a string is not null and not empty.
    /// </summary>
    public static string EnsureNotNullOrEmpty(this string? input, string paramName) =>
        !string.IsNullOrEmpty(input)
            ? input
            : throw new FiksArkivException($"Property cannot be null or empty: {paramName}");

    /// <summary>
    /// Ensures that a string is not empty. Null is allowed.
    /// </summary>
    public static string? EnsureNotEmpty(this string? input, string paramName) =>
        input is null || input.Length > 0
            ? input
            : throw new FiksArkivException($"Property cannot be empty: {paramName}");

    /// <summary>
    /// The filename as a file in the root of an ASiC-E package, or <c>null</c> when nothing usable is left.
    /// </summary>
    public static string? ToPackageFilename(this string? filename)
    {
        if (string.IsNullOrWhiteSpace(filename))
            return null;

        string name = filename[(filename.LastIndexOf('/') + 1)..];
        return string.IsNullOrWhiteSpace(name) ? null : SanitizePackageFilename(name);
    }

    internal static void ValidatePackageFilenames(this IEnumerable<string> filenames)
    {
        // KS keeps only the platform's file name. Root entries may differ by case.
        var names = new HashSet<string>(StringComparer.Ordinal);
        // File names can contain personal data. Only the payload position belongs in logs and workflow failures.
        int index = 0;
        foreach (string filename in filenames)
        {
            index++;
            string name = Path.GetFileName(filename);
            if (string.IsNullOrEmpty(name) || name != SanitizePackageFilename(name))
                throw new FiksIOPayloadException(
                    $"Payload {index} has a file name Fiks IO refuses: missing, `.`, `..`, `mimetype`, `META-INF`, "
                        + "over 65,535 UTF-8 bytes, or containing `\\`, a drive prefix or a character XML cannot hold."
                );
            if (!names.Add(name))
                throw new FiksIOPayloadException($"Payload {index} repeats the file name of an earlier payload.");
        }
    }

    private static string? SanitizePackageFilename(string name)
    {
        // KS writes the name into both the ZIP entry and the XML manifest.
        if (Encoding.UTF8.GetByteCount(name) > ushort.MaxValue)
            return null;

        char[]? sanitized = null;
        for (int i = 0; i < name.Length; i++)
        {
            if (char.IsSurrogatePair(name, i))
                i++;
            else if (name[i] == '\\' || !XmlConvert.IsXmlChar(name[i]))
                (sanitized ??= name.ToCharArray())[i] = '_';
        }
        if (sanitized is not null)
            name = new string(sanitized);
        if (name.Length >= 2 && char.IsAsciiLetter(name[0]) && name[1] == ':')
            name = $"{name[0]}_{name[2..]}";

        return
            name is "." or ".."
            || name.Equals("mimetype", StringComparison.OrdinalIgnoreCase)
            || name.Equals("META-INF", StringComparison.OrdinalIgnoreCase)
            ? null
            : name;
    }
}
