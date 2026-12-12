using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// One property as written in application metadata. Positions are zero-based UTF-16 offsets into
/// the owning document. Ranges include the first character and exclude the end.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract class MetadataProperty
{
    internal MetadataProperty(NanoJsonProperty property, int previousEnd)
    {
        PreviousEnd = previousEnd;
        Start = property.Key.Start;
        NameEnd = property.Key.End;
        ValueStart = property.Value.Start;
        End = property.Value.End;
    }

    /// <summary>The position after the previous value, or after the opening brace for the first property.</summary>
    internal int PreviousEnd { get; }

    /// <summary>The opening quote of the property name.</summary>
    internal int Start { get; }

    /// <summary>The position after the closing quote of the property name.</summary>
    internal int NameEnd { get; }

    /// <summary>The start of the value, including the opening quote for a string.</summary>
    public int ValueStart { get; }

    /// <summary>The position after the entire value, including the closing quote for a string.</summary>
    public int End { get; }
}

/// <summary>An explicit legacy <c>enablePdfCreation</c> declaration.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class PdfCreationDeclaration : MetadataProperty
{
    internal PdfCreationDeclaration(NanoJsonProperty property, int previousEnd, bool repeated)
        : base(property, previousEnd)
    {
        Enabled = property.Value.TryGetBool(out var value) ? value : null;
        IsRepeated = repeated;
    }

    /// <summary>The effective value, or <c>null</c> if it is not a boolean.</summary>
    public bool? Enabled { get; }

    /// <summary>Whether another declaration of this setting precedes it in the same object.</summary>
    public bool IsRepeated { get; }
}
