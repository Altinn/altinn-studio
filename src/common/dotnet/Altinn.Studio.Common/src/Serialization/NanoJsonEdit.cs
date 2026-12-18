using System;
using System.Collections.Generic;
using System.Text;

namespace Altinn.Studio.Common.Serialization;

/// <summary>
/// Changes to a JSON text that leave everything else as it is written: comments, spacing, line endings and the order of
/// properties. The changes are collected and made together, against the text the values were read from.
/// </summary>
/// <remarks>
/// A property added to an object takes the place of a property removed from the same object, so replacing one property
/// with another changes one line. A property added otherwise goes last, written as the property before it is written,
/// and so does an item added to a list.
/// A property or an item that is removed takes its comma with it, and its line when it has one to itself. A value
/// that is replaced by what it already says stays as it is written, with its spacing and comments. A value given on
/// several lines is indented as the line it is put on, with the line endings of the text, and an empty object that
/// is given one is written on lines of its own.
/// </remarks>
internal sealed class NanoJsonEdit
{
    private readonly string _source;
    private readonly List<Splice> _replacements = [];
    private readonly Dictionary<int, ContainerChanges> _containers = [];

    /// <summary>Starts changes to the text that the values to change were read from.</summary>
    public NanoJsonEdit(string source)
    {
        SerializationCompat.ThrowIfNull(source, nameof(source));
        _source = source;
    }

    /// <summary>Whether no change has been asked for.</summary>
    public bool IsEmpty => _replacements.Count == 0 && _containers.Count == 0;

    /// <summary>Replaces a value with JSON text.</summary>
    public void Replace(NanoJsonValue value, string json)
    {
        SerializationCompat.ThrowIfNull(json, nameof(json));
        if (!SaysTheSame(value.Start, value.End, json))
        {
            _replacements.Add(new Splice(value.Start, value.End, Indent(json, IndentationAt(value.Start))));
        }
    }

    /// <summary>
    /// JSON text for a value to put into a container, laid out as the lists and objects already in it are: as given
    /// when the container is on one line or most of them are, and otherwise with each property and item on a line of
    /// its own, one level of the text further in.
    /// </summary>
    public string LaidOutIn(NanoJsonValue container, string json)
    {
        SerializationCompat.ThrowIfNull(json, nameof(json));
        if (!OnLines(container) || !MostOnLines(container))
        {
            return json;
        }

        using var reader = new NanoJsonReader();
        if (!reader.TryRead(json, out NanoJsonValue root, out _))
        {
            throw new ArgumentException("The text is not one JSON value.", nameof(json));
        }

        var text = new StringBuilder(json.Length * 2);
        LayOut(root, text, Unit, string.Empty);
        return text.ToString();
    }

    private bool OnLines(NanoJsonValue value) =>
        _source.AsSpan(value.Start, value.End - value.Start).IndexOf('\n') >= 0;

    // Whether the lists and objects with something in them that the container holds are mostly written on lines of their
    // own. A container that holds none lays out what is added.
    private bool MostOnLines(NanoJsonValue container)
    {
        int onLines = 0;
        int onOneLine = 0;
        void Count(NanoJsonValue member)
        {
            if (member.Type is NanoJsonType.Object or NanoJsonType.Array && member.Count > 0)
            {
                if (OnLines(member))
                {
                    onLines++;
                }
                else
                {
                    onOneLine++;
                }
            }
        }

        if (container.Type == NanoJsonType.Object)
        {
            foreach (NanoJsonProperty property in container.EnumerateObject())
            {
                Count(property.Value);
            }
        }
        else if (container.Type == NanoJsonType.Array)
        {
            foreach (NanoJsonValue item in container.EnumerateArray())
            {
                Count(item);
            }
        }

        return onLines >= onOneLine;
    }

    private static void LayOut(NanoJsonValue value, StringBuilder text, string unit, string indentation)
    {
        string inner = indentation + unit;
        switch (value.Type)
        {
            case NanoJsonType.Object when value.Count > 0:
                text.Append('{');
                string separator = "\n";
                foreach (NanoJsonProperty property in value.EnumerateObject())
                {
                    text.Append(separator).Append(inner).Append(property.Key.ToString()).Append(": ");
                    LayOut(property.Value, text, unit, inner);
                    separator = ",\n";
                }

                text.Append('\n').Append(indentation).Append('}');
                break;
            case NanoJsonType.Array when value.Count > 0:
                text.Append('[');
                string between = "\n";
                foreach (NanoJsonValue item in value.EnumerateArray())
                {
                    text.Append(between).Append(inner);
                    LayOut(item, text, unit, inner);
                    between = ",\n";
                }

                text.Append('\n').Append(indentation).Append(']');
                break;
            default:
                text.Append(value.ToString());
                break;
        }
    }

    /// <summary>Gives a property of an object another name, and leaves its value as it is written.</summary>
    public void Rename(NanoJsonValue container, NanoJsonProperty property, string name)
    {
        SerializationCompat.ThrowIfNull(name, nameof(name));
        if (container.Type != NanoJsonType.Object)
        {
            throw new ArgumentException("The value is not a JSON object.", nameof(container));
        }

        foreach (NanoJsonProperty member in container.EnumerateObject())
        {
            if (member.Key.Start == property.Key.Start)
            {
                if (!property.IsPropertyName(name.AsSpan()))
                {
                    _replacements.Add(new Splice(property.Key.Start, property.Key.End, Quote(name)));
                }

                return;
            }
        }

        throw new ArgumentException("The property is not written in the object.", nameof(property));
    }

    /// <summary>Removes a property from the object it is written in.</summary>
    public void Remove(NanoJsonValue container, NanoJsonProperty property)
    {
        ContainerChanges changes = Changes(container, NanoJsonType.Object);
        foreach (NanoJsonProperty member in container.EnumerateObject())
        {
            if (member.Key.Start == property.Key.Start)
            {
                changes.Removed.Add(property.Key.Start);
                return;
            }
        }

        throw new ArgumentException("The property is not written in the object.", nameof(property));
    }

    /// <summary>Removes an item from the list it is written in.</summary>
    public void RemoveItem(NanoJsonValue list, NanoJsonValue item)
    {
        ContainerChanges changes = Changes(list, NanoJsonType.Array);
        foreach (NanoJsonValue member in list.EnumerateArray())
        {
            if (member.Start == item.Start)
            {
                changes.Removed.Add(item.Start);
                return;
            }
        }

        throw new ArgumentException("The item is not written in the list.", nameof(item));
    }

    /// <summary>Adds a property to an object, with its value as JSON text.</summary>
    public void Add(NanoJsonValue container, string name, string json)
    {
        SerializationCompat.ThrowIfNull(name, nameof(name));
        SerializationCompat.ThrowIfNull(json, nameof(json));
        Changes(container, NanoJsonType.Object).Added.Add((Quote(name), json));
    }

    /// <summary>
    /// Adds a property to an object ahead of the others, with its value as JSON text. It is written after the spacing
    /// that follows the opening brace, and followed by that spacing, so it is laid out as the property after it.
    /// </summary>
    public void AddFirst(NanoJsonValue container, string name, string json)
    {
        SerializationCompat.ThrowIfNull(name, nameof(name));
        SerializationCompat.ThrowIfNull(json, nameof(json));
        if (container.Type != NanoJsonType.Object)
        {
            throw new ArgumentException("The value is not a JSON object.", nameof(container));
        }

        int open = container.Start + 1;
        int first = open;
        while (_source[first] is ' ' or '\t' or '\r' or '\n')
        {
            first++;
        }

        var property = new StringBuilder().Append(Quote(name)).Append(": ").Append(json);
        if (container.Count > 0)
        {
            property.Append(',').Append(_source, open, first - open);
        }

        _replacements.Add(new Splice(first, first, property.ToString()));
    }

    /// <summary>
    /// Writes an object as the list of its values, in their order. Each value stays as it is written, with what is
    /// written ahead of its name. The names go, with their colons and the spacing after them.
    /// </summary>
    public void ToList(NanoJsonValue container)
    {
        if (container.Type != NanoJsonType.Object)
        {
            throw new ArgumentException("The value is not a JSON object.", nameof(container));
        }

        _replacements.Add(new Splice(container.Start, container.Start + 1, "["));
        foreach (NanoJsonProperty property in container.EnumerateObject())
        {
            int value = SkipTrivia(property.Key.End) + 1;
            while (_source[value] is ' ' or '\t' or '\r' or '\n')
            {
                value++;
            }

            _replacements.Add(new Splice(property.Key.Start, value, string.Empty));
        }

        _replacements.Add(new Splice(container.End - 1, container.End, "]"));
    }

    /// <summary>Adds an item to the end of a list, as JSON text.</summary>
    public void AddItem(NanoJsonValue list, string json)
    {
        SerializationCompat.ThrowIfNull(json, nameof(json));
        Changes(list, NanoJsonType.Array).Added.Add((string.Empty, json));
    }

    /// <summary>Writes a string as JSON text.</summary>
    public static string Quote(string value)
    {
        var writer = new NanoJsonWriter();
        writer.WriteStringValue(value);
        return writer.ToString();
    }

    /// <summary>The text with the changes made. The same text when there are none.</summary>
    /// <exception cref="InvalidOperationException">Two changes touch the same place.</exception>
    public string Apply()
    {
        if (IsEmpty)
        {
            return _source;
        }

        var splices = new List<Splice>(_replacements);
        foreach (ContainerChanges changes in _containers.Values)
        {
            Plan(changes, splices);
        }

        return Splice.Apply(_source, splices, "Two changes touch the same place in the JSON text.");
    }

    private void Plan(ContainerChanges changes, List<Splice> splices)
    {
        var members = new List<Member>();
        if (changes.Container.Type == NanoJsonType.Object)
        {
            foreach (NanoJsonProperty property in changes.Container.EnumerateObject())
            {
                members.Add(new Member(property.Key.Start, property.Key.End, property.Value.Start, property.Value.End));
            }
        }
        else
        {
            foreach (NanoJsonValue item in changes.Container.EnumerateArray())
            {
                members.Add(new Member(item.Start, item.Start, item.Start, item.End));
            }
        }

        // An added property takes the place of a removed one, in the order they were asked for.
        int added = 0;
        var removed = new bool[members.Count];
        for (int i = 0; i < members.Count; i++)
        {
            if (!changes.Removed.Contains(members[i].Start))
            {
                continue;
            }

            if (added < changes.Added.Count)
            {
                Member old = members[i];
                (string name, string json) = changes.Added[added++];
                if (SaysTheSame(old.ValueStart, old.End, json))
                {
                    splices.Add(new Splice(old.Start, old.NameEnd, name));
                }
                else
                {
                    string between = _source.Substring(old.NameEnd, old.ValueStart - old.NameEnd);
                    splices.Add(
                        new Splice(old.Start, old.End, name + between + Indent(json, IndentationAt(old.Start)))
                    );
                }
            }
            else
            {
                removed[i] = true;
            }
        }

        int floor = changes.Container.Start + 1;
        int keptEnd = floor;
        for (int i = 0; i < members.Count; i++)
        {
            if (removed[i])
            {
                floor = Remove(members[i], keptEnd, floor, splices);
            }
            else
            {
                keptEnd = members[i].End;
            }
        }

        if (added < changes.Added.Count)
        {
            Append(changes, members, added, splices);
        }
    }

    // Removes a property or an item with the comma that separated it from its neighbor, and its whole line when it has
    // one to itself. A comment next to it stays. Returns where the removal ends.
    private int Remove(Member member, int keptEnd, int floor, List<Splice> splices)
    {
        int start = member.Start;
        int end = member.End;
        int next = SkipTrivia(end);
        bool hasNextComma = _source[next] == ',';
        if (!hasNextComma)
        {
            // It is written last, so the comma to remove is the one after the last member that stays.
            int previous = SkipTrivia(keptEnd);
            if (previous < start && _source[previous] == ',')
            {
                splices.Add(new Splice(previous, previous + 1, string.Empty));
                floor = Math.Max(floor, previous + 1);
            }
        }

        bool commentInside = _source.AsSpan(member.NameEnd, member.ValueStart - member.NameEnd).IndexOf('/') >= 0;
        bool commentBeforeComma = hasNextComma && _source.AsSpan(end, next - end).IndexOf('/') >= 0;
        if (commentInside || commentBeforeComma)
        {
            var kept = new StringBuilder();
            if (member.ValueStart > member.NameEnd)
            {
                int colon = SkipTrivia(member.NameEnd);
                kept.Append(_source, member.NameEnd, colon - member.NameEnd)
                    .Append(_source, colon + 1, member.ValueStart - colon - 1);
            }

            if (hasNextComma)
            {
                kept.Append(_source, end, next - end);
            }

            int through = hasNextComma ? next + 1 : end;
            splices.Add(new Splice(start, through, kept.ToString()));
            return through;
        }

        if (hasNextComma)
        {
            end = next + 1;
        }

        while (_source[end] is ' ' or '\t')
        {
            end++;
        }

        if (_source[end] is '\r' or '\n')
        {
            while (start > floor && _source[start - 1] is ' ' or '\t')
            {
                start--;
            }

            if (start > 0 && _source[start - 1] is '\r' or '\n')
            {
                if (_source[end] == '\r')
                {
                    end++;
                }

                if (_source[end] == '\n')
                {
                    end++;
                }
            }
        }

        splices.Add(new Splice(start, end, string.Empty));
        return end;
    }

    private void Append(ContainerChanges changes, List<Member> members, int from, List<Splice> splices)
    {
        int open = changes.Container.Start + 1;
        var text = new StringBuilder();
        if (members.Count == 0)
        {
            int close = changes.Container.End - 1;
            bool onLines = false;
            for (int i = from; i < changes.Added.Count; i++)
            {
                onLines |= changes.Added[i].Json.AsSpan().IndexOf('\n') >= 0;
            }

            // Spacing between the braces gives way to the lines, and a comment keeps the object on one line.
            if (onLines && SkipTrivia(open) == close && _source.AsSpan(open, close - open).IndexOf('/') < 0)
            {
                string outer = IndentationAt(changes.Container.Start);
                string inner = outer + Unit;
                for (int i = from; i < changes.Added.Count; i++)
                {
                    (string name, string json) = changes.Added[i];
                    text.Append(i > from ? "," : string.Empty)
                        .Append(NewLine)
                        .Append(inner)
                        .Append(name)
                        .Append(name.Length > 0 ? ": " : string.Empty)
                        .Append(Indent(json, inner));
                }

                splices.Add(new Splice(open, close, text.Append(NewLine).Append(outer).ToString()));
                return;
            }

            for (int i = from; i < changes.Added.Count; i++)
            {
                (string name, string json) = changes.Added[i];
                text.Append(i > from ? ", " : string.Empty)
                    .Append(name)
                    .Append(name.Length > 0 ? ": " : string.Empty)
                    .Append(json);
            }

            splices.Add(new Splice(open, open, text.ToString()));
            return;
        }

        Member last = members[members.Count - 1];
        string between = _source.Substring(last.NameEnd, last.ValueStart - last.NameEnd);
        if (between.AsSpan().IndexOf('/') >= 0)
        {
            between = ": ";
        }

        int leadStart = last.Start;
        while (leadStart > open && _source[leadStart - 1] is ' ' or '\t' or '\r' or '\n')
        {
            leadStart--;
        }

        string indentation = IndentationAt(last.Start);
        for (int i = from; i < changes.Added.Count; i++)
        {
            (string name, string json) = changes.Added[i];
            text.Append(',')
                .Append(_source, leadStart, last.Start - leadStart)
                .Append(name)
                .Append(between)
                .Append(Indent(json, indentation));
        }

        splices.Add(new Splice(last.End, last.End, text.ToString()));
    }

    // The line ending of the text: the first one it has, or a line feed when it is on one line.
    private string NewLine
    {
        get
        {
            int feed = _source.AsSpan().IndexOf('\n');
            return feed > 0 && _source[feed - 1] == '\r' ? "\r\n" : "\n";
        }
    }

    // One level of indentation in the text: the spacing of its first indented line, or two spaces.
    private string Unit
    {
        get
        {
            int feed = _source.AsSpan().IndexOf('\n');
            while (feed >= 0)
            {
                int end = feed + 1;
                while (end < _source.Length && _source[end] is ' ' or '\t')
                {
                    end++;
                }

                if (end > feed + 1 && end < _source.Length && _source[end] is not ('\r' or '\n'))
                {
                    return _source.Substring(feed + 1, end - feed - 1);
                }

                int next = _source.AsSpan(feed + 1).IndexOf('\n');
                feed = next < 0 ? -1 : feed + 1 + next;
            }

            return "  ";
        }
    }

    // The spacing that the line with the offset on it starts with.
    private string IndentationAt(int offset)
    {
        int start = offset;
        while (start > 0 && _source[start - 1] is not ('\r' or '\n'))
        {
            start--;
        }

        int end = start;
        while (end < offset && _source[end] is ' ' or '\t')
        {
            end++;
        }

        return _source.Substring(start, end - start);
    }

    // A JSON text given on several lines, with each line after the first indented and ended as the text is.
    private string Indent(string json, string indentation)
    {
        if (json.AsSpan().IndexOf('\n') < 0)
        {
            return json;
        }

        string newLine = NewLine;
        var text = new StringBuilder(json.Length + 64);
        foreach (char c in json)
        {
            if (c == '\n')
            {
                text.Append(newLine).Append(indentation);
            }
            else if (c != '\r')
            {
                text.Append(c);
            }
        }

        return text.ToString();
    }

    // Whether a value as it is written says what a JSON text says: the same characters, apart from spacing and
    // comments between them.
    private bool SaysTheSame(int start, int end, string json)
    {
        int written = start;
        int other = 0;
        while (true)
        {
            written = SkipTrivia(_source, written, end);
            other = SkipTrivia(json, other, json.Length);
            if (written == end || other == json.Length)
            {
                return written == end && other == json.Length;
            }

            if (_source[written] != json[other])
            {
                return false;
            }

            // A string is compared as it is written, with the spaces in it.
            if (_source[written] == '"')
            {
                int close = written + 1;
                while (close < end && _source[close] != '"')
                {
                    close += _source[close] == '\\' ? 2 : 1;
                }

                int length = close + 1 - written;
                if (string.CompareOrdinal(_source, written, json, other, length) != 0 || other + length > json.Length)
                {
                    return false;
                }

                written += length;
                other += length;
            }
            else
            {
                written++;
                other++;
            }
        }
    }

    // The index of the first character from the offset that is neither whitespace nor part of a comment, or the end.
    private static int SkipTrivia(string text, int offset, int end)
    {
        while (offset < end)
        {
            if (text[offset] is ' ' or '\t' or '\r' or '\n')
            {
                offset++;
            }
            else if (text[offset] == '/' && offset + 1 < end && text[offset + 1] == '/')
            {
                while (offset < end && text[offset] is not ('\r' or '\n'))
                {
                    offset++;
                }
            }
            else if (text[offset] == '/' && offset + 1 < end && text[offset + 1] == '*')
            {
                int close = text.IndexOf("*/", offset + 2, StringComparison.Ordinal);
                offset = close < 0 ? end : close + 2;
            }
            else
            {
                break;
            }
        }

        return offset;
    }

    // The index of the first character at or after the offset that is neither whitespace nor part of a comment. The
    // text is JSON, so a comment that opens also closes and a value is followed by a comma or a bracket.
    private int SkipTrivia(int offset)
    {
        while (true)
        {
            switch (_source[offset])
            {
                case ' ' or '\t' or '\r' or '\n':
                    offset++;
                    break;
                case '/' when _source[offset + 1] == '/':
                    offset += 2;
                    while (offset < _source.Length && _source[offset] is not ('\r' or '\n'))
                    {
                        offset++;
                    }

                    break;
                case '/':
                    offset = _source.IndexOf("*/", offset + 2, StringComparison.Ordinal) + 2;
                    break;
                default:
                    return offset;
            }
        }
    }

    private ContainerChanges Changes(NanoJsonValue container, NanoJsonType type)
    {
        if (container.Type != type)
        {
            throw new ArgumentException(
                type == NanoJsonType.Object ? "The value is not a JSON object." : "The value is not a JSON list.",
                nameof(container)
            );
        }

        if (!_containers.TryGetValue(container.Start, out ContainerChanges? changes))
        {
            changes = new ContainerChanges(container);
            _containers.Add(container.Start, changes);
        }

        return changes;
    }

    // A property of an object or an item of a list. An item has no name, so its name ends where it starts.
    private readonly struct Member
    {
        public Member(int start, int nameEnd, int valueStart, int end)
        {
            Start = start;
            NameEnd = nameEnd;
            ValueStart = valueStart;
            End = end;
        }

        public int Start { get; }
        public int NameEnd { get; }
        public int ValueStart { get; }
        public int End { get; }
    }

    private sealed class ContainerChanges
    {
        public ContainerChanges(NanoJsonValue container)
        {
            Container = container;
        }

        public NanoJsonValue Container { get; }
        public HashSet<int> Removed { get; } = [];
        public List<(string Name, string Json)> Added { get; } = [];
    }
}
