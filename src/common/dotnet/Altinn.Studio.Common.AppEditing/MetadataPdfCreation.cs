using System;
using System.Collections.Generic;
using System.Text;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Common.AppEditing;

/// <summary>Edits explicit PDF flags in the metadata from which their positions were read.</summary>
public static class MetadataPdfCreation
{
    /// <summary>
    /// Removes the legacy boolean flags while preserving all other declarations, comments and formatting.
    /// Returns <c>null</c> when the declarations are ambiguous or have an unsupported shape.
    /// </summary>
    public static string? Remove(MetadataBindings document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.HasDuplicateDataTypes || document.HasInvalidDataTypes)
            return null;

        var flags = new List<PdfCreationDeclaration>();
        foreach (var binding in document.DataTypes)
        {
            if (binding.PdfCreation is { } flag)
                flags.Add(flag);
        }
        if (document.PdfCreation is { } root)
        {
            flags.Add(root);
            flags.Sort(static (first, second) => first.Start.CompareTo(second.Start));
        }
        if (flags.Count == 0)
            return document.Source;

        var result = new StringBuilder(document.Source.Length);
        var cursor = 0;
        foreach (var flag in flags)
        {
            if (flag.Enabled is null || flag.IsRepeated)
                return null;
            cursor = MetadataPropertyRemoval.Append(result, document.Source, cursor, flag);
        }
        return result.Append(document.Source, cursor, document.Source.Length - cursor).ToString();
    }
}
