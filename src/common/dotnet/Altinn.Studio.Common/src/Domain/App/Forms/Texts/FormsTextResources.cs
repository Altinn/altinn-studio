using System;
using System.Collections.Generic;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>A string at <c>resources[].id</c> with its one-based line number in the decoded source.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record TextResourceId(string Value, int Line);

/// <summary>
/// A single forms text resource file. The JSON shape is shared by v8 and v9. Property names
/// (<c>resources</c>, <c>id</c>) match ignoring case as the app runtime reads them, while repeated
/// declarations with different casing are rejected as duplicate keys. Resource ID values stay
/// case-sensitive. Which built-in keys a particular version looks up is separate from this document.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class FormsTextResources
{
    private FormsTextResources(ValueList<TextResourceId> ids) => Ids = ids;

    /// <summary>Every string ID in source order, including repeated IDs in separate entries.</summary>
    public ValueList<TextResourceId> Ids { get; }

    /// <summary>
    /// Reads decoded text without a byte order mark. Duplicate JSON properties, including differing
    /// casings of <c>resources</c> or <c>id</c>, are ambiguous. A document with the wrong shape
    /// returns null with no JSON syntax error.
    /// </summary>
    public static FormsTextResources? Parse(string source, out NanoReadError error)
    {
        using var reader = AppFileJson.CreateReader(allowDuplicateKeys: false);
        if (!reader.TryRead(source, out var root, out error) || root.Type != NanoJsonType.Object)
        {
            return null;
        }

        if (!TryReadUniqueProperty(root, "resources", source, out var resources, out error))
        {
            return null;
        }

        if (resources.Type is not (NanoJsonType.Array or NanoJsonType.Undefined or NanoJsonType.Null))
        {
            return null;
        }

        var ids = new List<TextResourceId>(resources.Count);
        int cursor = 0;
        int line = 1;
        foreach (var entry in resources.EnumerateArray())
        {
            if (!TryReadUniqueProperty(entry, "id", source, out var id, out error))
            {
                return null;
            }

            if (!id.TryGetString(out var value))
            {
                continue;
            }

            // Advance once through the source, including newlines in comments.
            while (cursor < id.Start)
            {
                char c = source[cursor++];
                if (c == '\n' || (c == '\r' && source[cursor] != '\n'))
                {
                    line++;
                }
            }
            ids.Add(new TextResourceId(value, line));
        }

        return new FormsTextResources([.. ids]);
    }

    private static bool TryReadUniqueProperty(
        NanoJsonValue parent,
        string name,
        string source,
        out NanoJsonValue value,
        out NanoReadError error
    )
    {
        value = default;
        error = default;
        foreach (var property in parent.EnumerateObject())
        {
            if (!property.IsPropertyNameIgnoreCase(name.AsSpan()))
            {
                continue;
            }

            if (value.Type != NanoJsonType.Undefined)
            {
                error = new NanoReadError(
                    NanoReadErrorKind.DuplicateKey,
                    $"Duplicate property name '{property.Name}'",
                    source,
                    property.Key.Start,
                    property.Key.End
                );
                value = default;
                return false;
            }

            value = property.Value;
        }

        return true;
    }
}
