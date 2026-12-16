using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The JSON schema of a data model (<c>App/models/{dataType}.schema.json</c>) as it is written. The frontend reads it
/// to decide whether a calculation returning <c>null</c> may clear a field.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class FormsDataModelSchemaDocument : IAppDocument
{
    private readonly JsonObjectFile _file;

    private FormsDataModelSchemaDocument(JsonObjectFile file) => _file = file;

    /// <summary>The text of the file.</summary>
    public TextContent Content => _file.Content;

    /// <summary>Problems found while opening the document. Always empty for a valid JSON object schema.</summary>
    public ValueList<AppFileProblem> Problems => [];

    /// <summary>Parses the bytes of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        ReadOnlySpan<byte> utf8,
        [NotNullWhen(true)] out FormsDataModelSchemaDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(utf8, out JsonObjectFile? file, out error)
            ? new FormsDataModelSchemaDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Parses the text of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        TextContent content,
        [NotNullWhen(true)] out FormsDataModelSchemaDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(content, out JsonObjectFile? file, out error)
            ? new FormsDataModelSchemaDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Starts a set of changes to the file.</summary>
    public AppFileEdit Edit() => new(this, Content);

    /// <summary>
    /// Whether <paramref name="field"/> can be resolved in this schema to a property whose definition can be made to
    /// accept <c>null</c>.
    /// </summary>
    public bool CanAllowNull(string field)
    {
        SerializationCompat.ThrowIfNull(field, nameof(field));
        if (HasDuplicateKeys(_file.Root))
        {
            return false;
        }

        return TryFindProperty(field, out NanoJsonValue property, out _, out _, out _)
            && Resolve(property, pureReferences: false).Type == NanoJsonType.Object;
    }

    internal NanoJsonValue Root => _file.Root;

    // Walks a dot-separated field path (stripping fixed row indices like [0]) through properties, items and pure $ref
    // ancestors. Reports the top-most pure $ref node encountered along the path (if any) and the remaining segments
    // from that node so a writer can inline only that use of a shared definition.
    internal bool TryFindProperty(
        string field,
        out NanoJsonValue property,
        out NanoJsonValue topRef,
        out string[] refPath,
        out bool refIsItems
    )
    {
        property = default;
        topRef = default;
        refPath = [];
        refIsItems = false;
        if (field.Length == 0)
        {
            return false;
        }

        string[] parts = field.Split('.');
        NanoJsonValue node = _file.Root;
        for (int index = 0; index < parts.Length; index++)
        {
            if (topRef.Type == NanoJsonType.Undefined && IsPureRef(node))
            {
                topRef = node;
                refPath = SliceParts(parts, index);
                refIsItems = false;
            }

            node = Resolve(node, pureReferences: true);
            if (node.Type != NanoJsonType.Object)
            {
                return false;
            }

            if (TryGetProperty(node, "items", out NanoJsonValue items) && items.Type == NanoJsonType.Object)
            {
                if (topRef.Type == NanoJsonType.Undefined && IsPureRef(items))
                {
                    topRef = items;
                    refPath = SliceParts(parts, index);
                    refIsItems = true;
                }

                node = Resolve(items, pureReferences: true);
                if (node.Type != NanoJsonType.Object)
                {
                    return false;
                }
            }

            string key = StripRowIndex(parts[index]);
            if (
                !TryGetProperty(node, "properties", out NanoJsonValue properties)
                || properties.Type != NanoJsonType.Object
                || !TryGetProperty(properties, key, out NanoJsonValue found)
                || found.Type != NanoJsonType.Object
            )
            {
                return false;
            }

            if (index == parts.Length - 1)
            {
                property = found;
                return true;
            }

            node = found;
        }

        return false;
    }

    internal NanoJsonValue Resolve(NanoJsonValue node, bool pureReferences)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (
            node.Type == NanoJsonType.Object
            && TryGetProperty(node, "$ref", out NanoJsonValue refValue)
            && refValue.TryGetString(out string reference)
        )
        {
            if (pureReferences && node.Count != 1)
            {
                return default;
            }

            if (!reference.StartsWith("#/", StringComparison.Ordinal) || !visited.Add(reference))
            {
                return default;
            }

            NanoJsonValue target = _file.Root;
            string[] segments = reference.Substring(2).Split('/');
            for (int i = 0; i < segments.Length; i++)
            {
                string key = UnescapePointer(segments[i]);
                if (target.Type != NanoJsonType.Object || !TryGetProperty(target, key, out target))
                {
                    return default;
                }
            }

            node = target;
        }

        return node.Type == NanoJsonType.Object ? node : default;
    }

    internal bool AcceptsNull(NanoJsonValue node, int depth = 0)
    {
        if (depth > 32)
        {
            return false;
        }

        if (node.Type == NanoJsonType.Boolean)
        {
            return node.GetBool();
        }

        if (node.Type != NanoJsonType.Object)
        {
            return false;
        }

        if (TryGetProperty(node, "$ref", out _) && !AcceptsNull(Resolve(node, pureReferences: false), depth + 1))
        {
            return false;
        }

        if (TryGetProperty(node, "type", out NanoJsonValue type))
        {
            if (!IsNullType(type) && !(type.Type == NanoJsonType.Array && ArrayHasNullType(type)))
            {
                return false;
            }
        }

        if (TryGetProperty(node, "enum", out NanoJsonValue choices))
        {
            if (choices.Type != NanoJsonType.Array || !ArrayHasNullValue(choices))
            {
                return false;
            }
        }

        if (TryGetProperty(node, "const", out NanoJsonValue constant) && constant.Type != NanoJsonType.Null)
        {
            return false;
        }

        if (TryGetProperty(node, "allOf", out NanoJsonValue allOf))
        {
            if (allOf.Type != NanoJsonType.Array)
            {
                return false;
            }

            foreach (NanoJsonValue option in allOf.EnumerateArray())
            {
                if (!AcceptsNull(option, depth + 1))
                {
                    return false;
                }
            }
        }

        if (TryGetProperty(node, "anyOf", out NanoJsonValue anyOf))
        {
            if (anyOf.Type != NanoJsonType.Array)
            {
                return false;
            }

            bool any = false;
            foreach (NanoJsonValue option in anyOf.EnumerateArray())
            {
                if (AcceptsNull(option, depth + 1))
                {
                    any = true;
                    break;
                }
            }

            if (!any)
            {
                return false;
            }
        }

        if (TryGetProperty(node, "oneOf", out NanoJsonValue oneOf))
        {
            if (oneOf.Type != NanoJsonType.Array)
            {
                return false;
            }

            int matching = 0;
            foreach (NanoJsonValue option in oneOf.EnumerateArray())
            {
                if (AcceptsNull(option, depth + 1))
                {
                    matching++;
                }
            }

            if (matching != 1)
            {
                return false;
            }
        }

        return !TryGetProperty(node, "not", out NanoJsonValue notSchema) || !AcceptsNull(notSchema, depth + 1);
    }

    internal static bool TryGetProperty(NanoJsonValue container, string name, out NanoJsonValue value)
    {
        int count = AppFileJson.Find(container, name, out NanoJsonProperty property, exactCase: true);
        if (count == 1)
        {
            value = property.Value;
            return true;
        }

        value = default;
        return false;
    }

    internal static bool IsPureRef(NanoJsonValue node) =>
        node.Type == NanoJsonType.Object && node.Count == 1 && TryGetProperty(node, "$ref", out _);

    internal static bool HasDuplicateKeys(NanoJsonValue value)
    {
        if (value.Type == NanoJsonType.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (NanoJsonProperty property in value.EnumerateObject())
            {
                if (!seen.Add(property.Name) || HasDuplicateKeys(property.Value))
                {
                    return true;
                }
            }
        }
        else if (value.Type == NanoJsonType.Array)
        {
            foreach (NanoJsonValue item in value.EnumerateArray())
            {
                if (HasDuplicateKeys(item))
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal static string UnescapePointer(string segment)
    {
        if (segment.AsSpan().IndexOf('~') < 0)
        {
            return segment;
        }

        var builder = new StringBuilder(segment.Length);
        for (int i = 0; i < segment.Length; i++)
        {
            if (segment[i] == '~' && i + 1 < segment.Length)
            {
                if (segment[i + 1] == '1')
                {
                    builder.Append('/');
                    i++;
                    continue;
                }

                if (segment[i + 1] == '0')
                {
                    builder.Append('~');
                    i++;
                    continue;
                }
            }

            builder.Append(segment[i]);
        }

        return builder.ToString();
    }

    internal static string StripRowIndex(string segment)
    {
        if (segment.AsSpan().IndexOf('[') < 0)
        {
            return segment;
        }

        var result = new StringBuilder(segment.Length);
        int i = 0;
        while (i < segment.Length)
        {
            if (segment[i] == '[')
            {
                int close = segment.IndexOf(']', i + 1);
                if (close > i + 1 && AllDigits(segment, i + 1, close))
                {
                    i = close + 1;
                    continue;
                }
            }

            result.Append(segment[i]);
            i++;
        }

        return result.ToString();
    }

    private static bool AllDigits(string text, int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            if (text[i] < '0' || text[i] > '9')
            {
                return false;
            }
        }

        return true;
    }

    private static string[] SliceParts(string[] parts, int from)
    {
        var sliced = new string[parts.Length - from];
        Array.Copy(parts, from, sliced, 0, sliced.Length);
        return sliced;
    }

    private static bool IsNullType(NanoJsonValue value) =>
        value.TryGetString(out string type) && string.Equals(type, "null", StringComparison.Ordinal);

    private static bool ArrayHasNullType(NanoJsonValue array)
    {
        foreach (NanoJsonValue item in array.EnumerateArray())
        {
            if (IsNullType(item))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ArrayHasNullValue(NanoJsonValue array)
    {
        foreach (NanoJsonValue item in array.EnumerateArray())
        {
            if (item.Type == NanoJsonType.Null)
            {
                return true;
            }
        }

        return false;
    }
}
