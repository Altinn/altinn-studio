using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>A decoded XML project file retaining its original encoding for round-trip edits.</summary>
internal readonly record struct ProjectXmlDocument(string Content, Func<string, byte[]> Encode);

/// <summary>
/// Centralized XML serialization (UTF-8 declaration, LF line endings) and multi-encoding project XML decoding.
/// </summary>
internal static class XmlText
{
    private static readonly UTF8Encoding _utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly UnicodeEncoding[] _utf16Encodings =
    [
        new(bigEndian: false, byteOrderMark: true),
        new(bigEndian: true, byteOrderMark: true),
    ];

    private static readonly Regex _xmlEncodingPattern = new(
        @"^\s*<\?xml[^>]*\bencoding\s*=\s*[""']([^""']+)[""']",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );

    /// <summary>
    /// Serializes <paramref name="document"/> with <c>\n</c> line endings and an explicit <c>utf-8</c>
    /// declaration (when <paramref name="omitXmlDeclaration"/> is false), avoiding UTF-16 <see cref="StringWriter"/> pitfalls.
    /// </summary>
    internal static string Serialize(XDocument document, bool omitXmlDeclaration = false, bool indent = true)
    {
        var settings = new XmlWriterSettings
        {
            OmitXmlDeclaration = omitXmlDeclaration,
            Indent = indent,
            NewLineChars = "\n",
            Encoding = _utf8NoBom,
        };
        using var writer = new Utf8StringWriter();
        using (var xml = XmlWriter.Create(writer, settings))
            document.WriteTo(xml);
        return writer.ToString();
    }

    /// <summary>
    /// Decodes a project XML file in its own encoding: its byte order mark (UTF-8, UTF-16 LE/BE),
    /// else its XML declaration, else strict UTF-8. Returns <c>null</c> for invalid UTF-8 or unknown encodings.
    /// </summary>
    internal static ProjectXmlDocument? TryDecodeProjectXml(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(Encoding.UTF8.Preamble))
        {
            return TextContent.TryDecode(bytes, out var decoded)
                ? new ProjectXmlDocument(
                    decoded.Value,
                    static updated => TextContent.From(updated, hasBom: true).Encode()
                )
                : null;
        }

        foreach (var unicode in _utf16Encodings)
        {
            var preamble = unicode.GetPreamble();
            if (bytes.StartsWith(preamble))
            {
                var text = unicode.GetString(bytes[preamble.Length..]);
                return new ProjectXmlDocument(text, updated => [.. preamble, .. unicode.GetBytes(updated)]);
            }
        }

        var declaration = _xmlEncodingPattern.Match(Encoding.ASCII.GetString(bytes[..Math.Min(bytes.Length, 200)]));
        if (!declaration.Success)
        {
            return TextContent.TryDecode(bytes, out var decoded)
                ? new ProjectXmlDocument(
                    decoded.Value,
                    static updated => TextContent.From(updated, hasBom: false).Encode()
                )
                : null;
        }

        try
        {
            var declared = Encoding.GetEncoding(declaration.Groups[1].Value);
            var text = declared.GetString(bytes);
            return new ProjectXmlDocument(text, declared.GetBytes);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private sealed class Utf8StringWriter() : StringWriter(CultureInfo.InvariantCulture)
    {
        public override Encoding Encoding => _utf8NoBom;
    }
}
