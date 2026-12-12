using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The task bindings declared in <c>config/applicationmetadata.json</c>. Each position refers to the
/// text that was parsed, so an editor can keep the spelling of values and the formatting around them.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class MetadataBindings
{
    private MetadataBindings(string source, NanoJsonValue root)
    {
        Source = source;
        NanoJsonValue dataTypes = default;
        int previousEnd = root.Start + 1;
        foreach (var property in root.EnumerateObject())
        {
            if (property.IsPropertyNameIgnoreCase("dataTypes".AsSpan()))
            {
                HasDuplicateDataTypes = dataTypes.Type != NanoJsonType.Undefined;
                dataTypes = property.Value;
            }
            else if (property.IsPropertyNameIgnoreCase("enablePdfCreation".AsSpan()))
            {
                PdfCreation = new PdfCreationDeclaration(property, previousEnd, PdfCreation is not null);
            }

            previousEnd = property.Value.End;
        }

        HasDataTypes = dataTypes.Type == NanoJsonType.Array;
        HasInvalidDataTypes = !HasDataTypes && dataTypes.Type != NanoJsonType.Undefined;
        if (HasDataTypes)
        {
            var bindings = new DataTypeBinding[dataTypes.Count];
            var index = 0;
            foreach (var dataType in dataTypes.EnumerateArray())
            {
                bindings[index++] = new DataTypeBinding(dataType);
            }

            DataTypes = new ValueList<DataTypeBinding>(bindings);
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
    public ValueList<DataTypeBinding> DataTypes { get; }

    /// <summary>
    /// Reads decoded text without an encoding preamble. Returns <c>null</c> for invalid JSON or a root other
    /// than an object. An object without <c>dataTypes</c> can still be inspected.
    /// </summary>
    public static MetadataBindings? Parse(string text)
    {
        using var reader = AppFileJson.CreateReader();
        return Parse(text, reader, out _);
    }

    // A caller checking more than the bindings can use the same document until it disposes its reader.
    internal static MetadataBindings? Parse(string text, NanoJsonReader reader, out NanoJsonValue root) =>
        reader.TryRead(text, out root, out _) && root.Type == NanoJsonType.Object
            ? new MetadataBindings(text, root)
            : null;
}
