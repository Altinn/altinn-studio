using System;
using System.Collections.Generic;

namespace Altinn.Studio.Common.Domain.App;

#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed partial class FormsMetadata
{
    /// <summary>
    /// Renames each unambiguous legacy contributor list to its schema spelling. Returns null if a rename
    /// would introduce a duplicate or the metadata has no unambiguous array to edit.
    /// </summary>
    public string? RenameLegacyContributors()
    {
        if (HasInvalidDataTypes || HasDuplicateDataTypes)
        {
            return null;
        }

        var writer = new MetadataWriter(Source);
        for (int i = 0; i < DataTypes.Count; i++)
        {
            var declarations = DataTypes[i].Contributors;
            for (int j = 0; j < declarations.Count; j++)
            {
                var property = declarations[j];
                if (!property.IsLegacy)
                {
                    continue;
                }
                if (declarations.Count > 1)
                {
                    return null;
                }

                writer.RenameContributorList(property);
            }
        }
        return writer.Finish();
    }

    /// <summary>
    /// Appends distinct content types to existing, nonempty lists. Supply one set of additions per data
    /// type in source order. An empty set leaves that entry alone, including malformed declarations.
    /// </summary>
    /// <exception cref="ArgumentException">The additions do not match the document or would narrow an open list.</exception>
    public string AddAllowedContentTypes(ReadOnlySpan<ValueList<string>> additions)
    {
        if (HasInvalidDataTypes || HasDuplicateDataTypes || additions.Length != DataTypes.Count)
        {
            throw new ArgumentException("Expected one list per data type in an unambiguous array.", nameof(additions));
        }

        var writer = new MetadataWriter(Source);
        for (int i = 0; i < additions.Length; i++)
        {
            var values = additions[i];
            if (values.Count == 0)
            {
                continue;
            }

            if (DataTypes[i].ContentTypes is not { IsInvalid: false, Values.Count: > 0 } list)
            {
                throw new ArgumentException("Only an existing restriction can be extended.", nameof(additions));
            }
            var seen = new HashSet<string>(list.Values, StringComparer.Ordinal);
            for (int j = 0; j < values.Count; j++)
            {
                if (string.IsNullOrWhiteSpace(values[j]) || !seen.Add(values[j]))
                {
                    throw new ArgumentException("Expected distinct new content types.", nameof(additions));
                }
            }

            writer.Append(list, values);
        }
        return writer.Finish();
    }
}
