using System;
using System.Collections.Generic;
using System.Text;

namespace Altinn.Studio.Common.Serialization;

/// <summary>
/// Changes to an XML text that leave everything else as it is written. The changes are collected and made together,
/// against the text the elements were read from.
/// </summary>
/// <remarks>
/// An element that is added is written as its neighbors are: on lines of its own and indented like them when they
/// are, and on the same line when they are not. Its name gets the prefix that stands for its namespace where it is
/// added. A namespace that has no prefix there is declared on the element added.
/// </remarks>
internal sealed class XmlSourceEdit
{
    private const string DefaultIndent = "  ";

    private readonly XmlSource _source;
    private readonly List<Splice> _splices = [];

    /// <summary>Starts changes to the text that the elements to change were read from.</summary>
    public XmlSourceEdit(XmlSource source)
    {
        SerializationCompat.ThrowIfNull(source, nameof(source));
        _source = source;
        int cr = source.Text.AsSpan().IndexOf('\r');
        int lf = source.Text.AsSpan().IndexOf('\n');
        NewLine =
            cr >= 0 && (lf < 0 || cr < lf)
                ? (cr + 1 < source.Text.Length && source.Text[cr + 1] == '\n' ? "\r\n" : "\r")
                : "\n";
    }

    /// <summary>Whether no change has been asked for.</summary>
    public bool IsEmpty => _splices.Count == 0;

    private string Text => _source.Text;

    private string NewLine { get; }

    /// <summary>Gives an element another name in the namespace it has, and keeps its prefix.</summary>
    public void Rename(XmlSourceElement element, string localName)
    {
        SerializationCompat.ThrowIfNull(localName, nameof(localName));
        string name = element.Prefix.Length == 0 ? localName : element.Prefix + ":" + localName;
        _splices.Add(new Splice(element.Start + 1, element.NameEnd, name));
        if (!element.IsEmpty)
        {
            int nameStart = element.EndTagStart + 2;
            _splices.Add(new Splice(nameStart, nameStart + (element.NameEnd - element.Start - 1), name));
        }
    }

    /// <summary>Gives an attribute another value.</summary>
    public void SetValue(XmlSourceAttribute attribute, string value)
    {
        SerializationCompat.ThrowIfNull(value, nameof(value));
        _splices.Add(new Splice(attribute.ValueStart, attribute.ValueEnd, Escape(value, Text[attribute.ValueEnd])));
    }

    /// <summary>Adds an attribute without a namespace to an element, after the ones it has.</summary>
    public void AddAttribute(XmlSourceElement element, string name, string value)
    {
        SerializationCompat.ThrowIfNull(name, nameof(name));
        SerializationCompat.ThrowIfNull(value, nameof(value));
        int at = element.Attributes.Count == 0 ? element.NameEnd : LastAttribute(element).ValueEnd + 1;
        _splices.Add(new Splice(at, at, " " + name + "=\"" + Escape(value, '"') + "\""));
    }

    /// <summary>Removes an attribute from an element, with the space before it.</summary>
    public void Remove(XmlSourceAttribute attribute)
    {
        int start = attribute.NameStart;
        while (char.IsWhiteSpace(Text[start - 1]))
        {
            start--;
        }

        _splices.Add(new Splice(start, attribute.ValueEnd + 1, string.Empty));
    }

    /// <summary>Makes a text all that an element holds.</summary>
    public void SetText(XmlSourceElement element, string text)
    {
        SerializationCompat.ThrowIfNull(text, nameof(text));
        string escaped = Escape(text, null);
        if (!element.IsEmpty)
        {
            _splices.Add(new Splice(element.StartTagEnd, element.EndTagStart, escaped));
            return;
        }

        (int slash, string name) = EmptyTag(element);
        _splices.Add(new Splice(slash, element.End, ">" + escaped + "</" + name + ">"));
    }

    /// <summary>
    /// Removes an element, with its line when it has the line to itself. What was removed inside it before is removed
    /// with it.
    /// </summary>
    public void Remove(XmlSourceElement element)
    {
        int start = element.Start;
        int end = element.End;
        if (LineStart(start) is { } lineStart && LineEnd(end) is { } lineEnd)
        {
            start = lineStart;
            end = lineEnd;
        }

        _splices.RemoveAll(splice =>
            splice.Text.Length == 0 && splice.Start < splice.End && splice.Start >= start && splice.End <= end
        );
        _splices.Add(new Splice(start, end, string.Empty));
    }

    /// <summary>Appends children together so a self-closing parent is opened only once.</summary>
    public void Append(XmlSourceElement parent, params XmlNewElement[] children)
    {
        SerializationCompat.ThrowIfNull(children, nameof(children));
        if (children.Length == 0)
            return;
        string? parentIndent = Indent(parent);
        string unit = IndentUnit(parent, parentIndent);
        string Contents(string? indent)
        {
            var text = new StringBuilder();
            foreach (var child in children)
            {
                SerializationCompat.ThrowIfNull(child, nameof(children));
                Write(text, child, parent, [], indent, unit);
            }
            return text.ToString();
        }

        if (parent.IsEmpty)
        {
            (int slash, string name) = EmptyTag(parent);
            string inside = parentIndent is null
                ? Contents(null)
                : NewLine + Contents(parentIndent + unit) + parentIndent;
            _splices.Add(new Splice(slash, parent.End, ">" + inside + "</" + name + ">"));
            return;
        }

        // On lines of its own when the end tag has its line to itself, and beside what is there when it has not.
        if (LineStart(parent.EndTagStart) is { } closeLine)
        {
            string closeIndent = Text.Substring(closeLine, parent.EndTagStart - closeLine);
            _splices.Add(new Splice(closeLine, closeLine, Contents(closeIndent + unit)));
        }
        else
        {
            _splices.Add(new Splice(parent.EndTagStart, parent.EndTagStart, Contents(null)));
        }
    }

    /// <summary>Adds an element just after another, in the element that one is in.</summary>
    public void InsertAfter(XmlSourceElement sibling, XmlNewElement added)
    {
        SerializationCompat.ThrowIfNull(added, nameof(added));
        XmlSourceElement parent =
            sibling.Parent ?? throw new ArgumentException("Nothing can follow the root element.", nameof(sibling));
        if (Indent(sibling) is { } indent && LineEnd(sibling.End) is { } lineEnd)
        {
            _splices.Add(
                new Splice(lineEnd, lineEnd, Write(added, parent, indent, IndentUnit(parent, Indent(parent))))
            );
        }
        else
        {
            _splices.Add(new Splice(sibling.End, sibling.End, Write(added, parent, null, DefaultIndent)));
        }
    }

    /// <summary>Adds an element just before another, in the element that one is in.</summary>
    public void InsertBefore(XmlSourceElement sibling, XmlNewElement added)
    {
        SerializationCompat.ThrowIfNull(added, nameof(added));
        XmlSourceElement parent =
            sibling.Parent ?? throw new ArgumentException("Nothing can come before the root element.", nameof(sibling));
        if (LineStart(sibling.Start) is { } lineStart)
        {
            string indent = Text.Substring(lineStart, sibling.Start - lineStart);
            _splices.Add(
                new Splice(lineStart, lineStart, Write(added, parent, indent, IndentUnit(parent, Indent(parent))))
            );
        }
        else
        {
            _splices.Add(new Splice(sibling.Start, sibling.Start, Write(added, parent, null, DefaultIndent)));
        }
    }

    /// <summary>The text with the changes made. The same text when there are none.</summary>
    /// <exception cref="InvalidOperationException">Two changes touch the same place.</exception>
    public string Apply()
    {
        if (IsEmpty)
        {
            return Text;
        }

        // A stable sort keeps what was added at one place in the order it was asked for.
        var ordered = new List<(Splice Splice, int Order)>(_splices.Count);
        for (int i = 0; i < _splices.Count; i++)
        {
            ordered.Add((_splices[i], i));
        }

        ordered.Sort(
            static (left, right) =>
                left.Splice.Start != right.Splice.Start
                    ? left.Splice.Start.CompareTo(right.Splice.Start)
                    : left.Order.CompareTo(right.Order)
        );

        var result = new StringBuilder(Text.Length + 256);
        int cursor = 0;
        foreach ((Splice splice, _) in ordered)
        {
            if (splice.Start < cursor)
            {
                throw new InvalidOperationException("Two changes touch the same place in the XML text.");
            }

            result.Append(Text, cursor, splice.Start - cursor).Append(splice.Text);
            cursor = splice.End;
        }

        return result.Append(Text, cursor, Text.Length - cursor).ToString();
    }

    // The element as text. With an indent it is on lines of its own, each ended by a line break. Without one it is on
    // one line and has no line break.
    private string Write(XmlNewElement element, XmlSourceElement scope, string? indent, string unit)
    {
        var text = new StringBuilder();
        Write(text, element, scope, [], indent, unit);
        return text.ToString();
    }

    private void Write(
        StringBuilder text,
        XmlNewElement element,
        XmlSourceElement scope,
        Dictionary<string, string> declared,
        string? indent,
        string unit
    )
    {
        string? declaration = null;
        if (!declared.TryGetValue(element.NamespaceUri, out string? prefix))
        {
            prefix = scope.PrefixOf(element.NamespaceUri);
            if (prefix is null)
            {
                prefix =
                    element.Prefix
                    ?? throw new InvalidOperationException($"No prefix stands for '{element.NamespaceUri}' here.");
                declaration = " xmlns:" + prefix + "=\"" + Escape(element.NamespaceUri, '"') + "\"";
                // The elements written inside this one are in the scope of its declaration.
                declared = new Dictionary<string, string>(declared, StringComparer.Ordinal)
                {
                    [element.NamespaceUri] = prefix,
                };
            }
        }

        string name = prefix.Length == 0 ? element.LocalName : prefix + ":" + element.LocalName;
        text.Append(indent).Append('<').Append(name).Append(declaration);
        foreach ((string attribute, string value) in element.Attributes)
        {
            text.Append(' ').Append(attribute).Append("=\"").Append(Escape(value, '"')).Append('"');
        }

        string end = indent is null ? string.Empty : NewLine;
        if (element.Children.Count > 0)
        {
            text.Append('>').Append(end);
            foreach (XmlNewElement child in element.Children)
            {
                Write(text, child, scope, declared, indent is null ? null : indent + unit, unit);
            }

            text.Append(indent).Append("</").Append(name).Append('>').Append(end);
        }
        else if (element.Text is { } content)
        {
            text.Append('>').Append(Escape(content, null)).Append("</").Append(name).Append('>').Append(end);
        }
        else
        {
            text.Append(" />").Append(end);
        }
    }

    // Where the one tag of an element without an end tag stops being a start tag, and the name it is written with.
    private (int Slash, string Name) EmptyTag(XmlSourceElement element)
    {
        int slash = element.End - 2;
        while (char.IsWhiteSpace(Text[slash - 1]))
        {
            slash--;
        }

        return (slash, Text.Substring(element.Start + 1, element.NameEnd - element.Start - 1));
    }

    private static XmlSourceAttribute LastAttribute(XmlSourceElement element) =>
        element.Attributes[element.Attributes.Count - 1];

    // What an element is indented with, or null when something is written before it on its line.
    private string? Indent(XmlSourceElement element) =>
        LineStart(element.Start) is { } lineStart ? Text.Substring(lineStart, element.Start - lineStart) : null;

    // One step of indentation in an element: what its first child on a line of its own is indented by beyond the
    // element itself, or two spaces.
    private string IndentUnit(XmlSourceElement parent, string? parentIndent)
    {
        if (parentIndent is not null)
        {
            foreach (XmlSourceElement child in parent.Children)
            {
                if (
                    Indent(child) is { } indent
                    && indent.Length > parentIndent.Length
                    && indent.StartsWith(parentIndent, StringComparison.Ordinal)
                )
                {
                    return indent.Substring(parentIndent.Length);
                }
            }
        }

        return DefaultIndent;
    }

    // The start of the line a place is on, when only spaces and tabs are before it on the line.
    private int? LineStart(int at)
    {
        int start = at;
        while (start > 0 && Text[start - 1] is ' ' or '\t')
        {
            start--;
        }

        return start == 0 || Text[start - 1] is '\n' or '\r' ? start : null;
    }

    // Just after the line break that ends the line a place is on, when only spaces and tabs are after it on the line.
    private int? LineEnd(int at)
    {
        int end = at;
        while (end < Text.Length && Text[end] is ' ' or '\t')
        {
            end++;
        }

        if (end < Text.Length && Text[end] == '\r')
        {
            end++;
            return end < Text.Length && Text[end] == '\n' ? end + 1 : end;
        }

        return end < Text.Length && Text[end] == '\n' ? end + 1 : null;
    }

    // In an attribute value the quote it is written in is escaped too.
    private static string Escape(string value, char? quote)
    {
        var escaped = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            _ = c switch
            {
                '&' => escaped.Append("&amp;"),
                '<' => escaped.Append("&lt;"),
                '>' when quote is null => escaped.Append("&gt;"),
                '"' when quote == '"' => escaped.Append("&quot;"),
                '\'' when quote == '\'' => escaped.Append("&apos;"),
                _ => escaped.Append(c),
            };
        }

        return escaped.ToString();
    }

    private readonly struct Splice
    {
        public Splice(int start, int end, string text)
        {
            Start = start;
            End = end;
            Text = text;
        }

        public int Start { get; }
        public int End { get; }
        public string Text { get; }
    }
}

/// <summary>
/// An element to add to an XML text: its name, its attributes, which have no namespace, and what it holds, which is
/// elements or a text.
/// </summary>
internal sealed class XmlNewElement
{
    /// <param name="namespaceUri">The namespace of its name.</param>
    /// <param name="localName">Its name in the namespace.</param>
    /// <param name="prefix">
    /// The prefix to declare for the namespace when none stands for it where the element is added.
    /// </param>
    /// <param name="text">The text it holds, or <c>null</c> when it holds none.</param>
    public XmlNewElement(string namespaceUri, string localName, string? prefix = null, string? text = null)
    {
        NamespaceUri = namespaceUri;
        LocalName = localName;
        Prefix = prefix;
        Text = text;
    }

    public string NamespaceUri { get; }
    public string LocalName { get; }
    public string? Prefix { get; }
    public string? Text { get; }
    public List<(string Name, string Value)> Attributes { get; } = [];
    public List<XmlNewElement> Children { get; } = [];

    public XmlNewElement With(XmlNewElement child)
    {
        Children.Add(child);
        return this;
    }

    public XmlNewElement With(string attribute, string value)
    {
        Attributes.Add((attribute, value));
        return this;
    }
}
