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
/// A single forms text resource file. The JSON shape and exact property names are shared by v8 and
/// v9. Which built-in keys a particular version looks up is separate from this document.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class FormsTextResources
{
    private FormsTextResources(string source, NanoJsonValue resources)
    {
        var ids = new List<TextResourceId>(resources.Count);
        int cursor = 0;
        int line = 1;
        foreach (var entry in resources.EnumerateArray())
        {
            var id = entry.GetProperty("id");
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
        Ids = [.. ids];
    }

    /// <summary>Every string ID in source order, including repeated IDs in separate entries.</summary>
    public ValueList<TextResourceId> Ids { get; }

    /// <summary>
    /// Reads decoded text without a byte order mark. Duplicate JSON properties are ambiguous. A
    /// document with the wrong shape returns null with no JSON syntax error.
    /// </summary>
    public static FormsTextResources? Parse(string source, out NanoReadError error)
    {
        using var reader = AppFileJson.CreateReader(allowDuplicateKeys: false);
        if (!reader.TryRead(source, out var root, out error) || root.Type != NanoJsonType.Object)
        {
            return null;
        }

        var resources = root.GetProperty("resources");
        return resources.Type is NanoJsonType.Array or NanoJsonType.Undefined or NanoJsonType.Null
            ? new FormsTextResources(source, resources)
            : null;
    }
}
