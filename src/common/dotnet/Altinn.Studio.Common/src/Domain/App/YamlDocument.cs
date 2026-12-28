using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A YAML file of an app that is read as its tree of mappings, lists and values, such as a v8 app's
/// <c>deployment/values.yaml</c>. Anchors and aliases are not read.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class YamlDocument : IAppDocument
{
    private const int MaxDepth = 64;

    private YamlDocument(TextContent content, YamlNode root)
    {
        Content = content;
        Root = root;
    }

    /// <summary>The text of the file.</summary>
    public TextContent Content { get; }

    /// <summary>The tree. A file without a document is an empty mapping.</summary>
    public YamlNode Root { get; }

    /// <summary>A file that is YAML has all its parts.</summary>
    public ValueList<AppFileProblem> Problems { get; } = [];

    /// <summary>Parses the bytes of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        ReadOnlySpan<byte> utf8,
        [NotNullWhen(true)] out YamlDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = null;
        if (!TextContent.TryDecode(utf8, out TextContent? content))
        {
            error = new AppFileError.NotUtf8();
            return false;
        }

        using var reader = new NanoYamlReader(allowDuplicateKeys: true, maxDepth: MaxDepth);
        var lines = new TextLines(content.Value);
        try
        {
            if (!reader.TryRead(content.Value, out NanoYamlValue root, out NanoReadError readError))
            {
                error = new AppFileError.NotYaml(lines.Position(readError.Index), readError.ToString());
                return false;
            }

            if (reader.DocumentCount > 1)
            {
                error = new AppFileError.NotYaml(new TextPosition(1, 1), "The file has more than one YAML document.");
                return false;
            }

            YamlNode? tree = reader.DocumentCount == 0 ? YamlNode.Mapping.Empty : Node(root, lines);
            if (tree is null)
            {
                error = new AppFileError.NotYaml(new TextPosition(1, 1), "The file uses an anchor or an alias.");
                return false;
            }

            document = new YamlDocument(content, tree);
            error = null;
            return true;
        }
        finally
        {
            lines.Dispose();
        }
    }

    /// <summary>Starts a set of changes to the file.</summary>
    public AppFileEdit Edit() => new(this, Content, new TextSourceEdit(Content.Value));

    // The node, or null when it or a node in it is an alias, which the tree does not resolve.
    private static YamlNode? Node(NanoYamlValue node, TextLines lines)
    {
        int line = lines.Position(node.Start).Line;
        switch (node.Type)
        {
            case NanoYamlType.Mapping:
                var fields = new List<YamlField>();
                foreach (NanoYamlProperty property in node.EnumerateObject())
                {
                    if (Node(property.Value, lines) is not { } fieldValue)
                    {
                        return null;
                    }

                    fields.Add(new YamlField(property.Name, fieldValue));
                }

                return new YamlNode.Mapping(fields, line);
            case NanoYamlType.Sequence:
                var items = new List<YamlNode>();
                foreach (NanoYamlValue item in node.EnumerateArray())
                {
                    if (Node(item, lines) is not { } itemValue)
                    {
                        return null;
                    }

                    items.Add(itemValue);
                }

                return new YamlNode.Sequence(items, line);
            case NanoYamlType.Alias:
                return null;
            default:
                YamlScalarKind kind = node.Type switch
                {
                    NanoYamlType.Null => YamlScalarKind.Null,
                    NanoYamlType.Boolean => YamlScalarKind.Boolean,
                    NanoYamlType.Integer => YamlScalarKind.WholeNumber,
                    NanoYamlType.Float => YamlScalarKind.Fraction,
                    _ => YamlScalarKind.Text,
                };
                string text = node.TryGetString(out string value) ? value : node.ToString();
                return new YamlNode.Scalar(text, kind, line);
        }
    }
}

/// <summary>What a YAML value is.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum YamlScalarKind
{
    /// <summary>A string.</summary>
    Text,

    /// <summary>A whole number.</summary>
    WholeNumber,

    /// <summary>A number with a fraction or an exponent.</summary>
    Fraction,

    /// <summary><c>true</c> or <c>false</c>.</summary>
    Boolean,

    /// <summary><c>null</c>, <c>~</c> or nothing.</summary>
    Null,
}

/// <summary>A field of a YAML mapping.</summary>
/// <param name="Name">The key, as a string.</param>
/// <param name="Value">The value.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record YamlField(string Name, YamlNode Value);

/// <summary>A node of a YAML tree, with the line of the file it starts on, which is 0 for a node no file has.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record YamlNode
{
    private YamlNode(int line)
    {
        Line = line;
    }

    /// <summary>The line it starts on, from 1, or 0 for a node no file has.</summary>
    public int Line { get; }

    /// <summary>A mapping of fields. A key that is there twice has the last of its values, as Helm reads it.</summary>
    public sealed record Mapping : YamlNode
    {
        internal Mapping(IEnumerable<YamlField> fields, int line)
            : base(line)
        {
            var byName = new Dictionary<string, int>(StringComparer.Ordinal);
            var unique = new List<YamlField>();
            foreach (YamlField field in fields)
            {
                if (byName.TryGetValue(field.Name, out int index))
                {
                    unique[index] = field;
                }
                else
                {
                    byName[field.Name] = unique.Count;
                    unique.Add(field);
                }
            }

            Fields = [.. unique];
        }

        internal static Mapping Empty { get; } = new([], 0);

        /// <summary>The fields, each name once, in the order of the file.</summary>
        public ValueList<YamlField> Fields { get; }

        /// <summary>The value of a field, or <c>null</c> when the mapping has none.</summary>
        public YamlNode? this[string name] => Fields.FirstOrDefault(f => f.Name == name)?.Value;
    }

    /// <summary>A list.</summary>
    public sealed record Sequence : YamlNode
    {
        internal Sequence(IEnumerable<YamlNode> items, int line)
            : base(line)
        {
            Items = [.. items];
        }

        /// <summary>The items, in order.</summary>
        public ValueList<YamlNode> Items { get; }
    }

    /// <summary>A single value.</summary>
    public sealed record Scalar : YamlNode
    {
        internal Scalar(string text, YamlScalarKind kind, int line)
            : base(line)
        {
            Text = text;
            Kind = kind;
        }

        /// <summary>The value: a string's text, and anything else as the file writes it.</summary>
        public string Text { get; }

        /// <summary>What the value is.</summary>
        public YamlScalarKind Kind { get; }
    }
}
