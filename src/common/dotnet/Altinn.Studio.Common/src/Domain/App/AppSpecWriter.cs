using System;
using System.Linq;
using System.Text;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>Writes an <see cref="AppSpec"/> as the text of <c>deployment/app.yaml</c>.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class AppSpecWriter
{
    private const int Indent = 2;

    /// <summary>
    /// The file with the spec's fields, in the order and with the values of its record, in YAML's block style. Reading
    /// the text gives the spec back.
    /// </summary>
    public static string Write(AppSpec spec)
    {
        SerializationCompat.ThrowIfNull(spec, nameof(spec));
        using NanoJsonReader reader = AppFileJson.CreateReader();
        if (!reader.TryRead(spec.Record(), out NanoJsonValue root, out NanoReadError error))
        {
            throw new InvalidOperationException($"The record of the spec is not JSON: {error.Message}");
        }

        var text = new StringBuilder();
        Fields(text, root, 0);
        return text.ToString();
    }

    /// <summary>Replaces the text of the file with the spec's.</summary>
    /// <exception cref="ArgumentException">The changes are not to <c>deployment/app.yaml</c>.</exception>
    public static void Replace(AppFileEdit edit, AppSpec spec)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        if (edit.Document is not AppSpecDocument document)
        {
            throw new ArgumentException("The changes are not to deployment/app.yaml.", nameof(edit));
        }

        edit.Text.Replace(0, document.Content.Value.Length, Write(spec));
    }

    private static void Fields(StringBuilder text, NanoJsonValue mapping, int depth)
    {
        foreach (NanoJsonProperty field in mapping.EnumerateObject())
        {
            text.Append(' ', depth * Indent).Append(field.Name).Append(':');
            Value(text, field.Value, depth);
        }
    }

    // The value after a field's name and colon, or after a list's dash.
    private static void Value(StringBuilder text, NanoJsonValue value, int depth)
    {
        switch (value.Type)
        {
            case NanoJsonType.Object when value.EnumerateObject().Any():
                text.Append('\n');
                Fields(text, value, depth + 1);
                break;
            case NanoJsonType.Object:
                text.Append(" {}\n");
                break;
            case NanoJsonType.Array when value.EnumerateArray().Any():
                text.Append('\n');
                foreach (NanoJsonValue item in value.EnumerateArray())
                {
                    text.Append(' ', (depth + 1) * Indent).Append('-');
                    Value(text, item, depth + 1);
                }

                break;
            case NanoJsonType.Array:
                text.Append(" []\n");
                break;
            case NanoJsonType.String:
                text.Append(' ').Append(Scalar(value.GetString())).Append('\n');
                break;
            default:
                text.Append(' ').Append(value.ToString()).Append('\n');
                break;
        }
    }

    // A string as it is, when YAML reads it as that string, and in double quotes otherwise, such as a number or a
    // word that YAML 1.1 reads as a boolean.
    private static string Scalar(string value)
    {
        if (IsPlain(value))
        {
            return value;
        }

        // A JSON string is a double-quoted scalar in YAML 1.2.
        var writer = new NanoJsonWriter();
        writer.WriteStringValue(value);
        return writer.ToString();
    }

    private static bool IsPlain(string value)
    {
        if (
            value.Length == 0
            || !(AsciiText.IsLetterOrDigit(value[0]) || value[0] == '/')
            || !value.All(c => AsciiText.IsLetterOrDigit(c) || c is '.' or '_' or '/' or '~' or '-')
            || value.ToUpperInvariant() is "Y" or "N" or "YES" or "NO" or "ON" or "OFF"
        )
        {
            return false;
        }

        using var reader = new NanoYamlReader(maxDepth: 2);
        return reader.TryRead("v: " + value, out NanoYamlValue root, out _)
            && root.Type == NanoYamlType.Mapping
            && root.EnumerateObject().Single().Value is { Type: NanoYamlType.String } read
            && read.GetString() == value;
    }
}
