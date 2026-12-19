using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Xml;

namespace Altinn.Studio.Common.Serialization;

/// <summary>
/// An XML text read once and kept as it is written, with where each element and attribute is written in it. It is what
/// a change to the text is made against, so that everything the change does not touch stays as written: comments,
/// spacing, the order of attributes and the prefixes of namespaces.
/// </summary>
/// <remarks>
/// The XML reader of the platform says what the text means and where each node starts. The places of the tags are
/// then read from the text itself, and a text in which a tag is not where the reader says is refused.
/// </remarks>
internal sealed class XmlSource
{
    internal const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";

    private XmlSource(string text, XmlSourceElement root, bool ignoresDocumentType)
    {
        Text = text;
        Root = root;
        IgnoresDocumentType = ignoresDocumentType;
    }

    /// <summary>The text as written.</summary>
    public string Text { get; }

    /// <summary>The element that holds all others.</summary>
    public XmlSourceElement Root { get; }

    /// <summary>Whether a document type declaration was read past rather than refused.</summary>
    public bool IgnoresDocumentType { get; }

    /// <summary>Reads a text, or says where it is not XML. A document type declaration is refused.</summary>
    public static bool TryRead(string text, [NotNullWhen(true)] out XmlSource? source, out XmlReadError error) =>
        TryRead(text, ignoreDocumentType: false, out source, out error);

    /// <summary>
    /// Reads a text, or says where it is not XML. A document type declaration is refused, or read past without
    /// using it, as MSBuild reads a project file. Nothing it declares is then known, so a reference to an entity it
    /// declares is not XML.
    /// </summary>
    public static bool TryRead(
        string text,
        bool ignoreDocumentType,
        [NotNullWhen(true)] out XmlSource? source,
        out XmlReadError error
    )
    {
        SerializationCompat.ThrowIfNull(text, nameof(text));
        source = null;
        error = default;
        try
        {
            var lines = LineStarts(text);
            using var input = new StringReader(text);
            using var reader = XmlReader.Create(
                input,
                new XmlReaderSettings
                {
                    DtdProcessing = ignoreDocumentType ? DtdProcessing.Ignore : DtdProcessing.Prohibit,
                    XmlResolver = null,
                }
            );
            var position = (IXmlLineInfo)reader;
            XmlSourceElement? root = null;
            XmlSourceElement? current = null;
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        var element = ReadStartTag(text, reader, Offset(lines, position), current);
                        root ??= element;
                        current?.AddChild(element);
                        if (!reader.IsEmptyElement)
                        {
                            current = element;
                        }

                        break;
                    case XmlNodeType.EndElement when current is not null:
                        current.Close(text, Offset(lines, position));
                        current = current.Parent;
                        break;
                    case XmlNodeType.Text or XmlNodeType.CDATA when current is not null:
                        current.AddText(reader.Value);
                        break;
                    case XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace when current is not null:
                        current.AddWhitespace(reader.Value);
                        break;
                }
            }

            if (root is null)
            {
                error = new XmlReadError(1, 1, "The text has no element.");
                return false;
            }

            source = new XmlSource(text, root, ignoreDocumentType);
            return true;
        }
        catch (XmlException exception)
        {
            error = new XmlReadError(exception.LineNumber, exception.LinePosition, exception.Message);
            return false;
        }
        catch (FormatException exception)
        {
            error = new XmlReadError(0, 0, exception.Message);
            return false;
        }
    }

    // The reader is on an element, which it places at the first character of its name.
    private static XmlSourceElement ReadStartTag(string text, XmlReader reader, int nameStart, XmlSourceElement? parent)
    {
        Expect(text, nameStart - 1, '<');
        int at = NameEnd(text, nameStart);
        Expect(text, nameStart, at, reader.Name);
        var element = new XmlSourceElement(
            parent,
            reader.Prefix,
            reader.LocalName,
            reader.NamespaceURI,
            ((IXmlLineInfo)reader).LineNumber,
            nameStart - 1,
            at
        );

        bool empty = reader.IsEmptyElement;
        var attributes = new List<XmlSourceAttribute>(reader.AttributeCount);
        for (int index = 0; index < reader.AttributeCount; index++)
        {
            reader.MoveToAttribute(index);
            int start = SkipWhitespace(text, at);
            int end = NameEnd(text, start);
            Expect(text, start, end, reader.Name);
            int quote = SkipWhitespace(text, end);
            Expect(text, quote, '=');
            quote = SkipWhitespace(text, quote + 1);
            if (text[quote] is not ('"' or '\''))
            {
                throw new FormatException("An attribute is not where the reader read it.");
            }

            int close = text.IndexOf(text[quote], quote + 1, StringComparison.Ordinal);
            attributes.Add(
                new XmlSourceAttribute(
                    reader.Prefix,
                    reader.LocalName,
                    reader.NamespaceURI,
                    reader.Value,
                    start,
                    end,
                    quote + 1,
                    close
                )
            );
            at = close + 1;
        }

        reader.MoveToElement();
        at = SkipWhitespace(text, at);
        if (empty)
        {
            Expect(text, at++, '/');
        }

        Expect(text, at, '>');
        element.Open(attributes, at + 1, empty);
        return element;
    }

    // Where each line starts, with the line breaks the XML reader counts: a line feed, a carriage return, or both.
    private static List<int> LineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n' || (text[i] == '\r' && (i + 1 == text.Length || text[i + 1] != '\n')))
            {
                starts.Add(i + 1);
            }
        }

        return starts;
    }

    private static int Offset(List<int> lines, IXmlLineInfo position)
    {
        if (position.LineNumber < 1 || position.LineNumber > lines.Count)
        {
            throw new FormatException("A node is not on a line of the text.");
        }

        return lines[position.LineNumber - 1] + position.LinePosition - 1;
    }

    private static int NameEnd(string text, int start)
    {
        int at = start;
        while (at < text.Length && !char.IsWhiteSpace(text[at]) && text[at] is not ('/' or '>' or '='))
        {
            at++;
        }

        return at;
    }

    private static int SkipWhitespace(string text, int at)
    {
        while (at < text.Length && char.IsWhiteSpace(text[at]))
        {
            at++;
        }

        return at;
    }

    internal static void Expect(string text, int at, char expected)
    {
        if (at < 0 || at >= text.Length || text[at] != expected)
        {
            throw new FormatException($"'{expected}' is not where the reader read it.");
        }
    }

    private static void Expect(string text, int start, int end, string expected)
    {
        if (end - start != expected.Length || string.CompareOrdinal(text, start, expected, 0, expected.Length) != 0)
        {
            throw new FormatException($"'{expected}' is not where the reader read it.");
        }
    }
}

/// <summary>Where a text stops being XML, and why.</summary>
internal readonly struct XmlReadError
{
    public XmlReadError(int line, int column, string message)
    {
        Line = line;
        Column = column;
        Message = message;
    }

    public int Line { get; }
    public int Column { get; }
    public string Message { get; }
}

/// <summary>An element of an <see cref="XmlSource"/>: what it is, and where its tags are written.</summary>
internal sealed class XmlSourceElement
{
    private readonly List<XmlSourceElement> _children = [];
    private IReadOnlyList<XmlSourceAttribute> _attributes = [];
    private string? _text;
    private string? _whitespace;

    internal XmlSourceElement(
        XmlSourceElement? parent,
        string prefix,
        string localName,
        string namespaceUri,
        int line,
        int start,
        int nameEnd
    )
    {
        Parent = parent;
        Prefix = prefix;
        LocalName = localName;
        NamespaceUri = namespaceUri;
        Line = line;
        Start = start;
        NameEnd = nameEnd;
    }

    public XmlSourceElement? Parent { get; }

    /// <summary>The prefix its name is written with, or empty when it has none.</summary>
    public string Prefix { get; }

    public string LocalName { get; }
    public string NamespaceUri { get; }

    /// <summary>The line its start tag is on, from 1.</summary>
    public int Line { get; }

    /// <summary>The <c>&lt;</c> of the start tag.</summary>
    public int Start { get; }

    /// <summary>Just after the name in the start tag.</summary>
    public int NameEnd { get; }

    /// <summary>Just after the start tag.</summary>
    public int StartTagEnd { get; private set; }

    /// <summary>Whether it is written as one tag, <c>&lt;a/&gt;</c>, with no end tag.</summary>
    public bool IsEmpty { get; private set; }

    /// <summary>The <c>&lt;</c> of the end tag. Where the one tag ends when it <see cref="IsEmpty"/>.</summary>
    public int EndTagStart { get; private set; }

    /// <summary>Just after the element.</summary>
    public int End { get; private set; }

    public IReadOnlyList<XmlSourceAttribute> Attributes => _attributes;

    /// <summary>The elements written directly in it, in order.</summary>
    public IReadOnlyList<XmlSourceElement> Children => _children;

    /// <summary>
    /// The text written directly in it, as the reader gives it, from its first text to its last: the whitespace
    /// between two texts is part of it, and the whitespace that only sets elements apart is not. Empty when it has
    /// none.
    /// </summary>
    public string Text => _text ?? string.Empty;

    /// <summary>The first element directly in it with a name, or <c>null</c>.</summary>
    public XmlSourceElement? Child(string namespaceUri, string localName)
    {
        foreach (XmlSourceElement child in _children)
        {
            if (child.Is(namespaceUri, localName))
            {
                return child;
            }
        }

        return null;
    }

    public bool Is(string namespaceUri, string localName) =>
        string.Equals(LocalName, localName, StringComparison.Ordinal)
        && string.Equals(NamespaceUri, namespaceUri, StringComparison.Ordinal);

    /// <summary>The attribute with a name, or <c>null</c>. An attribute without a prefix has no namespace.</summary>
    public XmlSourceAttribute? Attribute(string namespaceUri, string localName)
    {
        foreach (XmlSourceAttribute attribute in _attributes)
        {
            if (
                string.Equals(attribute.LocalName, localName, StringComparison.Ordinal)
                && string.Equals(attribute.NamespaceUri, namespaceUri, StringComparison.Ordinal)
            )
            {
                return attribute;
            }
        }

        return null;
    }

    /// <summary>
    /// The prefix that stands for a namespace here: empty for the default namespace, and <c>null</c> when no prefix
    /// in scope stands for it. A name without a prefix is in no namespace where no default namespace is declared.
    /// </summary>
    public string? PrefixOf(string namespaceUri)
    {
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        for (XmlSourceElement? element = this; element is not null; element = element.Parent)
        {
            foreach (XmlSourceAttribute attribute in element._attributes)
            {
                if (!string.Equals(attribute.NamespaceUri, XmlSource.XmlnsNamespace, StringComparison.Ordinal))
                {
                    continue;
                }

                // xmlns="..." declares the default namespace, and xmlns:p="..." the prefix p. An inner declaration
                // of a prefix hides an outer one.
                string prefix = attribute.Prefix.Length == 0 ? string.Empty : attribute.LocalName;
                if (hidden.Add(prefix) && string.Equals(attribute.Value, namespaceUri, StringComparison.Ordinal))
                {
                    return prefix;
                }
            }
        }

        return namespaceUri.Length == 0 && !hidden.Contains(string.Empty) ? string.Empty : null;
    }

    internal void AddChild(XmlSourceElement child) => _children.Add(child);

    internal void AddText(string text)
    {
        // Whitespace before the first text is not part of it, and whitespace after the last one is never added.
        _text = _text is null ? text : _text + _whitespace + text;
        _whitespace = null;
    }

    internal void AddWhitespace(string whitespace) => _whitespace += whitespace;

    internal void Open(IReadOnlyList<XmlSourceAttribute> attributes, int startTagEnd, bool empty)
    {
        _attributes = attributes;
        StartTagEnd = startTagEnd;
        IsEmpty = empty;
        EndTagStart = startTagEnd;
        End = startTagEnd;
    }

    // The reader places an end tag at the first character of its name.
    internal void Close(string text, int nameStart)
    {
        XmlSource.Expect(text, nameStart - 2, '<');
        EndTagStart = nameStart - 2;
        End = text.IndexOf('>', nameStart, StringComparison.Ordinal) + 1;
    }
}

/// <summary>An attribute of an element of an <see cref="XmlSource"/>: what it says, and where it is written.</summary>
internal sealed class XmlSourceAttribute
{
    internal XmlSourceAttribute(
        string prefix,
        string localName,
        string namespaceUri,
        string value,
        int nameStart,
        int nameEnd,
        int valueStart,
        int valueEnd
    )
    {
        Prefix = prefix;
        LocalName = localName;
        NamespaceUri = namespaceUri;
        Value = value;
        NameStart = nameStart;
        NameEnd = nameEnd;
        ValueStart = valueStart;
        ValueEnd = valueEnd;
    }

    public string Prefix { get; }
    public string LocalName { get; }
    public string NamespaceUri { get; }

    /// <summary>The value, as the reader gives it.</summary>
    public string Value { get; }

    public int NameStart { get; }
    public int NameEnd { get; }

    /// <summary>Just after the opening quote.</summary>
    public int ValueStart { get; }

    /// <summary>The closing quote.</summary>
    public int ValueEnd { get; }
}
