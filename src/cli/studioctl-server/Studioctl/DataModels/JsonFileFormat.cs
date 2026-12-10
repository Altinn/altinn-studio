using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Altinn.Studio.StudioctlServer.Studioctl.DataModels;

/// <summary>
/// How a JSON file is laid out, so that a rewrite of it changes only the values that changed.
/// </summary>
internal sealed record JsonFileFormat(
    bool HasBom,
    string NewLine,
    bool EndsWithNewLine,
    bool Indented,
    char IndentCharacter,
    int IndentSize
)
{
    private const int MaxIndentSize = 127;
    private static readonly UTF8Encoding _utf8WithoutBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Reads the layout of a file. A file without indented lines is written with two spaces, unless it is on one line.
    /// </summary>
    /// <param name="text">The text of the file, without its byte order mark.</param>
    /// <param name="hasBom">Whether the file starts with a UTF-8 byte order mark.</param>
    public static JsonFileFormat Detect(string text, bool hasBom)
    {
        var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var endsWithNewLine = text.EndsWith('\n');
        var indented = text.TrimEnd().Contains('\n', StringComparison.Ordinal);
        var (indentCharacter, indentSize) = DetectIndentation(text);
        return new JsonFileFormat(hasBom, newLine, endsWithNewLine, indented, indentCharacter, indentSize);
    }

    /// <summary>
    /// Serializes <paramref name="node"/> in this layout, escaping only what JSON requires, as Designer does for
    /// the application metadata.
    /// </summary>
    public byte[] Serialize(JsonNode node)
    {
        var options = new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            WriteIndented = Indented,
            IndentCharacter = IndentCharacter,
            IndentSize = IndentSize,
            NewLine = NewLine,
        };
        var text = node.ToJsonString(options);
        if (EndsWithNewLine)
            text += NewLine;

        var bytes = _utf8WithoutBom.GetBytes(text);
        return HasBom ? [0xEF, 0xBB, 0xBF, .. bytes] : bytes;
    }

    private static (char Character, int Size) DetectIndentation(string text)
    {
        foreach (var line in text.Split('\n'))
        {
            var content = line.TrimEnd('\r');
            var indentation = content.Length - content.TrimStart(' ', '\t').Length;
            if (indentation == 0 || indentation == content.Length)
                continue;

            var character = content[0];
            var size = content.TakeWhile(c => c == character).Count();
            return (character, Math.Min(size, MaxIndentSize));
        }

        return (' ', 2);
    }
}
