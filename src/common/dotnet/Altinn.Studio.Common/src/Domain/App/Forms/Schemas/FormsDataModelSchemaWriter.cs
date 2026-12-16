using System;
using System.Collections.Generic;
using System.Text;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Changes a <see cref="FormsDataModelSchemaDocument"/> through an <see cref="AppFileEdit"/> so fields written by
/// nullable calculations accept <c>null</c>. Everything it does not change stays as written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class FormsDataModelSchemaWriter
{
    private static readonly string[] _wrappingKeywords = ["$ref", "enum", "const", "allOf", "anyOf", "oneOf", "not"];

    private readonly AppFileEdit _edit;

    /// <summary>A writer into the changes of one schema document.</summary>
    public FormsDataModelSchemaWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
    }

    /// <summary>
    /// Updates the schema so every field in <paramref name="fields"/> accepts <c>null</c>. Returns <c>true</c> when at
    /// least one property changed.
    /// </summary>
    public bool AllowNull(ValueList<string> fields)
    {
        var document = (FormsDataModelSchemaDocument)_edit.Document;
        if (fields.Count == 0 || FormsDataModelSchemaDocument.HasDuplicateKeys(document.Root))
        {
            return false;
        }

        string source = document.Content.Value;
        var seenFields = new HashSet<string>(StringComparer.Ordinal);
        var editedDirect = new HashSet<(int Start, int End)>();
        var refGroups =
            new Dictionary<
                (int Start, int End),
                (NanoJsonValue RefNode, List<(string[] Path, bool IsItems)> Targets)
            >();
        bool changed = false;

        foreach (string field in fields)
        {
            if (!seenFields.Add(field))
            {
                continue;
            }

            if (
                !document.TryFindProperty(
                    field,
                    out NanoJsonValue property,
                    out NanoJsonValue topRef,
                    out string[] refPath,
                    out bool refIsItems
                )
            )
            {
                continue;
            }

            if (document.AcceptsNull(property))
            {
                continue;
            }

            if (topRef.Type == NanoJsonType.Undefined)
            {
                if (!editedDirect.Add((property.Start, property.End)))
                {
                    continue;
                }

                ApplyDirectNullability(property, source);
                changed = true;
            }
            else
            {
                var key = (topRef.Start, topRef.End);
                if (!refGroups.TryGetValue(key, out var group))
                {
                    group = (topRef, new List<(string[] Path, bool IsItems)>());
                    refGroups.Add(key, group);
                }

                group.Targets.Add((refPath, refIsItems));
            }
        }

        foreach (var group in refGroups.Values)
        {
            NanoJsonValue resolved = document.Resolve(group.RefNode, pureReferences: true);
            if (resolved.Type != NanoJsonType.Object)
            {
                continue;
            }

            SchemaNode root = SchemaNode.From(resolved, source);
            var seenInGroup = new HashSet<string>(StringComparer.Ordinal);
            bool groupChanged = false;
            foreach (var (path, isItems) in group.Targets)
            {
                string key = (isItems ? "I:" : "O:") + NormalizedPath(path);
                if (seenInGroup.Add(key) && AllowNullInNode(document, root, path, isItems, source))
                {
                    groupChanged = true;
                }
            }

            if (groupChanged)
            {
                _edit.Json.Replace(group.RefNode, root.ToJson(0));
                changed = true;
            }
        }

        return changed;
    }

    private void ApplyDirectNullability(NanoJsonValue property, string source)
    {
        bool wrap = NeedsAnyOfWrap(property);
        if (!wrap && FormsDataModelSchemaDocument.TryGetProperty(property, "type", out NanoJsonValue type))
        {
            if (type.TryGetString(out string name))
            {
                _edit.Json.Replace(type, "[" + NanoJsonEdit.Quote(name) + ", \"null\"]");
                return;
            }

            if (type.Type == NanoJsonType.Array)
            {
                _edit.Json.AddItem(type, "\"null\"");
                return;
            }
        }

        SchemaNode wrapped = WrapAnyOf(SchemaNode.From(property, source));
        _edit.Json.Replace(property, wrapped.ToJson(0));
    }

    private static bool AllowNullInNode(
        FormsDataModelSchemaDocument document,
        SchemaNode root,
        string[] path,
        bool rootIsItems,
        string source
    )
    {
        SchemaNode? current = root;
        for (int index = 0; index < path.Length; index++)
        {
            current = InlineRef(document, current, source);
            if (current is null || current.Kind != SchemaNodeKind.Object)
            {
                return false;
            }

            bool checkItems = index > 0 || !rootIsItems;
            if (checkItems && current.TryGet("items", out SchemaNode? items) && items?.Kind == SchemaNodeKind.Object)
            {
                current = InlineRef(document, items, source);
                if (current is null || current.Kind != SchemaNodeKind.Object)
                {
                    return false;
                }
            }

            string key = FormsDataModelSchemaDocument.StripRowIndex(path[index]);
            if (
                !current.TryGet("properties", out SchemaNode? properties)
                || properties is null
                || properties.Kind != SchemaNodeKind.Object
                || !properties.TryGet(key, out SchemaNode? property)
                || property is null
                || property.Kind != SchemaNodeKind.Object
            )
            {
                return false;
            }

            if (index == path.Length - 1)
            {
                if (MakeNullable(properties, key, property))
                {
                    return true;
                }

                return false;
            }

            current = property;
        }

        return false;
    }

    private static SchemaNode? InlineRef(FormsDataModelSchemaDocument document, SchemaNode? node, string source)
    {
        if (node is null || node.Kind != SchemaNodeKind.Object)
        {
            return node;
        }

        if (!node.TryGet("$ref", out SchemaNode? refNode))
        {
            return node;
        }

        if (node.Properties.Count != 1 || refNode is null || refNode.Kind != SchemaNodeKind.String)
        {
            return null;
        }

        string reference = refNode.StringValue ?? string.Empty;
        NanoJsonValue resolved = ResolvePointer(document, reference);
        if (resolved.Type != NanoJsonType.Object)
        {
            return null;
        }

        SchemaNode inlined = SchemaNode.From(resolved, source);
        node.ReplaceContents(inlined);
        return node;
    }

    private static NanoJsonValue ResolvePointer(FormsDataModelSchemaDocument document, string reference)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        NanoJsonValue node = default;
        string currentRef = reference;
        while (true)
        {
            if (!currentRef.StartsWith("#/", StringComparison.Ordinal) || !visited.Add(currentRef))
            {
                return default;
            }

            NanoJsonValue target = document.Root;
            string[] segments = currentRef.Substring(2).Split('/');
            for (int i = 0; i < segments.Length; i++)
            {
                string key = FormsDataModelSchemaDocument.UnescapePointer(segments[i]);
                if (
                    target.Type != NanoJsonType.Object
                    || !FormsDataModelSchemaDocument.TryGetProperty(target, key, out target)
                )
                {
                    return default;
                }
            }

            if (target.Type != NanoJsonType.Object)
            {
                return default;
            }

            if (FormsDataModelSchemaDocument.TryGetProperty(target, "$ref", out NanoJsonValue nextRef))
            {
                if (target.Count != 1 || !nextRef.TryGetString(out string next))
                {
                    return default;
                }

                currentRef = next;
                continue;
            }

            node = target;
            break;
        }

        return node;
    }

    private static bool MakeNullable(SchemaNode properties, string key, SchemaNode schema)
    {
        bool wrap = false;
        foreach (string keyword in _wrappingKeywords)
        {
            if (schema.TryGet(keyword, out _))
            {
                wrap = true;
                break;
            }
        }

        if (!wrap && schema.TryGet("type", out SchemaNode? type) && type is not null)
        {
            if (type.Kind == SchemaNodeKind.String)
            {
                if (string.Equals(type.StringValue, "null", StringComparison.Ordinal))
                {
                    return false;
                }

                schema.Set("type", SchemaNode.Array([type, SchemaNode.String("null")]));
                return true;
            }

            if (type.Kind == SchemaNodeKind.Array)
            {
                foreach (SchemaNode item in type.Items)
                {
                    if (
                        item.Kind == SchemaNodeKind.String
                        && string.Equals(item.StringValue, "null", StringComparison.Ordinal)
                    )
                    {
                        return false;
                    }
                }

                type.Items.Add(SchemaNode.String("null"));
                return true;
            }
        }

        properties.Set(key, WrapAnyOf(schema));
        return true;
    }

    private static SchemaNode WrapAnyOf(SchemaNode original)
    {
        // The frontend supports a scalar type inside anyOf, not a singleton type array.
        if (original.TryGet("type", out SchemaNode? branchTypes) && branchTypes is { Kind: SchemaNodeKind.Array })
        {
            var nonNull = new List<SchemaNode>();
            foreach (SchemaNode item in branchTypes.Items)
            {
                if (
                    !(
                        item.Kind == SchemaNodeKind.String
                        && string.Equals(item.StringValue, "null", StringComparison.Ordinal)
                    )
                )
                {
                    nonNull.Add(item);
                }
            }

            if (nonNull.Count == 1)
            {
                original.Set("type", nonNull[0]);
            }
        }

        var nullBranch = SchemaNode.Object();
        nullBranch.Set("type", SchemaNode.String("null"));
        var wrapper = SchemaNode.Object();
        wrapper.Set("anyOf", SchemaNode.Array([original, nullBranch]));
        return wrapper;
    }

    private static string NormalizedPath(string[] path)
    {
        var builder = new StringBuilder();
        for (int i = 0; i < path.Length; i++)
        {
            if (i > 0)
            {
                builder.Append('.');
            }

            builder.Append(FormsDataModelSchemaDocument.StripRowIndex(path[i]));
        }

        return builder.ToString();
    }

    private static bool NeedsAnyOfWrap(NanoJsonValue schema)
    {
        foreach (string keyword in _wrappingKeywords)
        {
            if (FormsDataModelSchemaDocument.TryGetProperty(schema, keyword, out _))
            {
                return true;
            }
        }

        return false;
    }

    private enum SchemaNodeKind
    {
        Object,
        Array,
        String,
        Raw,
    }

    private sealed class SchemaNode
    {
        private SchemaNode(SchemaNodeKind kind, string? text)
        {
            Kind = kind;
            if (kind == SchemaNodeKind.String)
            {
                StringValue = text;
            }
            else if (kind == SchemaNodeKind.Raw)
            {
                RawJson = text;
            }
        }

        public SchemaNodeKind Kind { get; private set; }

        public string? StringValue { get; private set; }

        public string? RawJson { get; private set; }

        public List<(string Key, SchemaNode Value)> Properties { get; private set; } = [];

        public List<SchemaNode> Items { get; private set; } = [];

        public static SchemaNode Object() => new(SchemaNodeKind.Object, null);

        public static SchemaNode Array(IEnumerable<SchemaNode> items)
        {
            var node = new SchemaNode(SchemaNodeKind.Array, null);
            node.Items.AddRange(items);
            return node;
        }

        public static SchemaNode String(string value) => new(SchemaNodeKind.String, value);

        public static SchemaNode From(NanoJsonValue value, string source)
        {
            switch (value.Type)
            {
                case NanoJsonType.Object:
                    var obj = Object();
                    foreach (NanoJsonProperty property in value.EnumerateObject())
                    {
                        obj.Properties.Add((property.Name, From(property.Value, source)));
                    }

                    return obj;
                case NanoJsonType.Array:
                    var list = new List<SchemaNode>(value.Count);
                    foreach (NanoJsonValue item in value.EnumerateArray())
                    {
                        list.Add(From(item, source));
                    }

                    return Array(list);
                case NanoJsonType.String:
                    return String(value.GetString());
                default:
                    return new SchemaNode(SchemaNodeKind.Raw, source.Substring(value.Start, value.End - value.Start));
            }
        }

        public bool TryGet(string key, out SchemaNode? value)
        {
            for (int i = 0; i < Properties.Count; i++)
            {
                if (string.Equals(Properties[i].Key, key, StringComparison.Ordinal))
                {
                    value = Properties[i].Value;
                    return true;
                }
            }

            value = null;
            return false;
        }

        public void Set(string key, SchemaNode value)
        {
            for (int i = 0; i < Properties.Count; i++)
            {
                if (string.Equals(Properties[i].Key, key, StringComparison.Ordinal))
                {
                    Properties[i] = (key, value);
                    return;
                }
            }

            Properties.Add((key, value));
        }

        public void ReplaceContents(SchemaNode other)
        {
            Kind = other.Kind;
            StringValue = other.StringValue;
            RawJson = other.RawJson;
            Properties = other.Properties;
            Items = other.Items;
        }

        public string ToJson(int indent)
        {
            var builder = new StringBuilder();
            Write(builder, indent);
            return builder.ToString();
        }

        private void Write(StringBuilder builder, int indent)
        {
            switch (Kind)
            {
                case SchemaNodeKind.String:
                    builder.Append(NanoJsonEdit.Quote(StringValue ?? string.Empty));
                    break;
                case SchemaNodeKind.Raw:
                    builder.Append(RawJson);
                    break;
                case SchemaNodeKind.Array:
                    if (Items.Count == 0)
                    {
                        builder.Append("[]");
                        break;
                    }

                    builder.Append("[\n");
                    string itemIndent = new(' ', indent + 2);
                    for (int i = 0; i < Items.Count; i++)
                    {
                        if (i > 0)
                        {
                            builder.Append(",\n");
                        }

                        builder.Append(itemIndent);
                        Items[i].Write(builder, indent + 2);
                    }

                    builder.Append('\n').Append(' ', indent).Append(']');
                    break;
                case SchemaNodeKind.Object:
                    if (Properties.Count == 0)
                    {
                        builder.Append("{}");
                        break;
                    }

                    builder.Append("{\n");
                    string propIndent = new(' ', indent + 2);
                    for (int i = 0; i < Properties.Count; i++)
                    {
                        if (i > 0)
                        {
                            builder.Append(",\n");
                        }

                        builder.Append(propIndent).Append(NanoJsonEdit.Quote(Properties[i].Key)).Append(": ");
                        Properties[i].Value.Write(builder, indent + 2);
                    }

                    builder.Append('\n').Append(' ', indent).Append('}');
                    break;
            }
        }
    }
}
