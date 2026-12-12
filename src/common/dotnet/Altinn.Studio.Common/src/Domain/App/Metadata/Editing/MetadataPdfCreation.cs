namespace Altinn.Studio.Common.Domain.App;

#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed partial class MetadataBindings
{
    /// <summary>
    /// Removes all explicit <c>enablePdfCreation</c> flags, preserving comments and other properties.
    /// Returns the original text if no flags exist or <c>null</c> if any declaration is ambiguous.
    /// </summary>
    public string? RemovePdfCreation()
    {
        var root = PdfCreation;
        if (HasDuplicateDataTypes || HasInvalidDataTypes || root is { Enabled: null } or { IsRepeated: true })
        {
            return null;
        }

        var writer = new MetadataWriter(Source);
        for (int i = 0; i < DataTypes.Count; i++)
        {
            if (DataTypes[i].PdfCreation is not { } flag)
            {
                continue;
            }
            if (flag.Enabled is null || flag.IsRepeated)
            {
                return null;
            }

            // The root flag must be either before the entire array or after it.
            if (root is not null && root.Start < flag.Start)
            {
                writer.Remove(root);
                root = null;
            }
            writer.Remove(flag);
        }

        if (root is not null)
        {
            writer.Remove(root);
        }
        return writer.Finish();
    }
}
