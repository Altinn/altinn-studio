using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The declarations shared by forms app versions. Each position refers to the decoded text that was parsed.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class FormsApplicationMetadata
{
    private FormsApplicationMetadata(string source, NanoJsonValue root)
    {
        Source = source;
        NanoJsonValue dataTypes = default;
        foreach (var property in root.EnumerateObject())
        {
            if (property.IsPropertyNameIgnoreCase("dataTypes".AsSpan()))
            {
                HasDuplicateDataTypes = dataTypes.Type != NanoJsonType.Undefined;
                dataTypes = property.Value;
            }
            else if (property.IsPropertyNameIgnoreCase("enablePdfCreation".AsSpan()))
            {
                PdfCreation = new PdfCreationDeclaration(property, PdfCreation is not null);
            }
        }

        HasDataTypes = dataTypes.Type == NanoJsonType.Array;
        HasInvalidDataTypes = !HasDataTypes && dataTypes.Type != NanoJsonType.Undefined;
        if (HasDataTypes)
        {
            var declarations = new DataTypeDeclaration[dataTypes.Count];
            var index = 0;
            foreach (var dataType in dataTypes.EnumerateArray())
            {
                declarations[index++] = new DataTypeDeclaration(dataType);
            }

            DataTypes = new ValueList<DataTypeDeclaration>(declarations);
        }
    }

    /// <summary>The decoded text, including comments, escapes and whitespace.</summary>
    public string Source { get; }

    /// <summary>The legacy root flag, if present. Only per-data-type flags identify tasks.</summary>
    public PdfCreationDeclaration? PdfCreation { get; }

    /// <summary>Whether the effective <c>dataTypes</c> property holds an array.</summary>
    public bool HasDataTypes { get; }

    /// <summary>Whether <c>dataTypes</c> is present but its effective value is not an array.</summary>
    public bool HasInvalidDataTypes { get; }

    /// <summary>Whether another <c>dataTypes</c> property preceded the last one the app reads.</summary>
    public bool HasDuplicateDataTypes { get; }

    /// <summary>Every item of the effective array in order, including invalid entries and repeated IDs.</summary>
    public ValueList<DataTypeDeclaration> DataTypes { get; }

    /// <summary>
    /// Reads decoded text without an encoding preamble. Returns <c>null</c> for invalid JSON or a root other
    /// than an object. An object without <c>dataTypes</c> can still be inspected.
    /// </summary>
    public static FormsApplicationMetadata? Parse(TextContent content)
    {
        SerializationCompat.ThrowIfNull(content, nameof(content));
        return Parse(content.Value);
    }

    /// <summary>
    /// Reads decoded text without an encoding preamble. Returns <c>null</c> for invalid JSON or a root other
    /// than an object. An object without <c>dataTypes</c> can still be inspected.
    /// </summary>
    public static FormsApplicationMetadata? Parse(string text)
    {
        using var reader = AppFileJson.CreateReader();
        return reader.TryRead(text, out var root, out _) && root.Type == NanoJsonType.Object
            ? new FormsApplicationMetadata(text, root)
            : null;
    }
}
