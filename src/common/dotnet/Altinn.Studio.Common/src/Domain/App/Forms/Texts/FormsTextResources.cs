using System;
using System.Collections.Generic;
using System.Text;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A string at <c>resources[].id</c>. Its decoded value is used for lookup. Start and End delimit the
/// quoted JSON token in the decoded source, as zero-based UTF-16 offsets. Line is one-based.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
readonly record struct TextResourceId(string Value, int Start, int End, int Line);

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
    private readonly string _source;

    private FormsTextResources(string source, NanoJsonValue resources)
    {
        _source = source;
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
            ids.Add(new TextResourceId(value, id.Start, id.End, line));
        }
        Ids = new ValueList<TextResourceId>(ids.ToArray());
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

    /// <summary>
    /// Applies one replacement per ID. Null keeps the original token, including its escapes. Returns
    /// null if the resulting document cannot be verified against the requested ID sequence.
    /// </summary>
    public string? RenameIds(ReadOnlySpan<string?> replacements)
    {
        if (replacements.Length != Ids.Count)
        {
            throw new ArgumentException("Expected one replacement per text ID.", nameof(replacements));
        }

        StringBuilder? result = null;
        int cursor = 0;
        for (int i = 0; i < Ids.Count; i++)
        {
            var id = Ids[i];
            if (replacements[i] is not { } name || name == id.Value)
            {
                continue;
            }
            var json = new NanoJsonWriter();
            json.WriteStringValue(name);
            result ??= new StringBuilder(_source.Length);
            result.Append(_source, cursor, id.Start - cursor).Append(json.ToString());
            cursor = id.End;
        }
        if (result is null)
        {
            return _source;
        }

        var text = result.Append(_source, cursor, _source.Length - cursor).ToString();
        var candidate = Parse(text, out _);
        if (candidate is null || candidate.Ids.Count != Ids.Count)
        {
            return null;
        }
        for (int i = 0; i < Ids.Count; i++)
        {
            if (candidate.Ids[i].Value != (replacements[i] ?? Ids[i].Value))
            {
                return null;
            }
        }
        return text;
    }
}
