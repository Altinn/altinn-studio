using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A contributor list declared on a forms data type. Both property spellings can be present.
/// Which list takes effect is separate from whether a spelling can be changed safely.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class ContributorDeclaration : MetadataProperty
{
    /// <summary>The misspelling accepted by older apps and still read by v9.</summary>
    public const string LegacyName = "allowedContributers";

    /// <summary>The spelling in the application metadata schema.</summary>
    public const string Name = "allowedContributors";

    internal ContributorDeclaration(NanoJsonProperty property, int previousEnd)
        : base(property, previousEnd)
    {
        IsLegacy = property.IsPropertyNameIgnoreCase(LegacyName.AsSpan());
    }

    /// <summary>Whether this declaration uses the older spelling, ignoring case.</summary>
    public bool IsLegacy { get; }
}

/// <summary>
/// The effective allowedContentTypes property. Only a nonempty list containing exclusively
/// strings can be extended without restricting an open list or guessing at malformed input.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class AllowedContentTypes : MetadataProperty
{
    internal AllowedContentTypes(NanoJsonProperty property, int previousEnd)
        : base(property, previousEnd)
    {
        var value = property.Value;
        if (value.Type != NanoJsonType.Array)
        {
            IsInvalid = value.Type != NanoJsonType.Null;
            return;
        }

        string[] entries = new string[value.Count];
        int index = 0;
        foreach (var item in value.EnumerateArray())
        {
            if (!item.TryGetString(out var entry))
            {
                IsInvalid = true;
                return;
            }
            entries[index++] = entry;
            LastItemStart = item.Start;
            LastItemEnd = item.End;
        }

        Values = new ValueList<string>(entries);
    }

    /// <summary>Whether the value is neither null nor a list of strings.</summary>
    public bool IsInvalid { get; }

    /// <summary>Values in declaration order. Check <see cref="IsInvalid"/> before editing.</summary>
    public ValueList<string> Values { get; }

    internal int LastItemStart { get; }
    internal int LastItemEnd { get; }
}
