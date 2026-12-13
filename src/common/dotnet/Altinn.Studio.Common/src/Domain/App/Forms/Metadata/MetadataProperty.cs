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
    internal MetadataProperty(NanoJsonProperty property)
    {
        ValueStart = property.Value.Start;
        End = property.Value.End;
    }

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
    internal PdfCreationDeclaration(NanoJsonProperty property, bool repeated)
        : base(property)
    {
        Enabled = property.Value.TryGetBool(out var value) ? value : null;
        IsRepeated = repeated;
    }

    /// <summary>The effective value, or <c>null</c> if it is not a boolean.</summary>
    public bool? Enabled { get; }

    /// <summary>Whether another declaration of this setting precedes it in the same object.</summary>
    public bool IsRepeated { get; }
}
