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
/// with another changes one line. A property added otherwise goes last, written as the property before it is written.
/// </remarks>
internal sealed class NanoJsonEdit
{
    private readonly string _source;
    private readonly List<Splice> _replacements = [];
    private readonly Dictionary<int, ObjectChanges> _objects = [];

    /// <summary>Starts changes to the text that the values to change were read from.</summary>
    public NanoJsonEdit(string source)
    {
        SerializationCompat.ThrowIfNull(source, nameof(source));
        _source = source;
    }

    /// <summary>Whether no change has been asked for.</summary>
    public bool IsEmpty => _replacements.Count == 0 && _objects.Count == 0;

    /// <summary>Replaces a value with JSON text.</summary>
    public void Replace(NanoJsonValue value, string json)
    {
        SerializationCompat.ThrowIfNull(json, nameof(json));
        _replacements.Add(new Splice(value.Start, value.End, json));
    }

    /// <summary>Removes a property from the object it is written in.</summary>
    public void Remove(NanoJsonValue container, NanoJsonProperty property)
    {
        ObjectChanges changes = Changes(container);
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

    /// <summary>Adds a property to an object, with its value as JSON text.</summary>
    public void Add(NanoJsonValue container, string name, string json)
    {
        SerializationCompat.ThrowIfNull(name, nameof(name));
        SerializationCompat.ThrowIfNull(json, nameof(json));
        Changes(container).Added.Add((Quote(name), json));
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
        foreach (ObjectChanges changes in _objects.Values)
        {
            Plan(changes, splices);
        }

        // A stable sort keeps an insertion ahead of a removal that starts at the same place.
        var ordered = new List<(Splice Splice, int Order)>(splices.Count);
        for (int i = 0; i < splices.Count; i++)
        {
            ordered.Add((splices[i], i));
        }

        ordered.Sort(
            static (left, right) =>
                left.Splice.Start != right.Splice.Start
                    ? left.Splice.Start.CompareTo(right.Splice.Start)
                    : left.Order.CompareTo(right.Order)
        );

        var result = new StringBuilder(_source.Length + 64);
        int cursor = 0;
        foreach ((Splice splice, _) in ordered)
        {
            if (splice.Start < cursor)
            {
                throw new InvalidOperationException("Two changes touch the same place in the JSON text.");
            }

            result.Append(_source, cursor, splice.Start - cursor).Append(splice.Text);
            cursor = splice.End;
        }

        return result.Append(_source, cursor, _source.Length - cursor).ToString();
    }

    private void Plan(ObjectChanges changes, List<Splice> splices)
    {
        var members = new List<NanoJsonProperty>();
        foreach (NanoJsonProperty member in changes.Container.EnumerateObject())
        {
            members.Add(member);
        }

        // An added property takes the place of a removed one, in the order they were asked for.
        int added = 0;
        var removed = new bool[members.Count];
        for (int i = 0; i < members.Count; i++)
        {
            if (!changes.Removed.Contains(members[i].Key.Start))
            {
                continue;
            }

            if (added < changes.Added.Count)
            {
                NanoJsonProperty old = members[i];
                (string name, string json) = changes.Added[added++];
                string between = _source.Substring(old.Key.End, old.Value.Start - old.Key.End);
                splices.Add(new Splice(old.Key.Start, old.Value.End, name + between + json));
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
                keptEnd = members[i].Value.End;
            }
        }

        if (added < changes.Added.Count)
        {
            Append(changes, members, added, splices);
        }
    }

    // Removes a property with the comma that separated it from its neighbor, and its whole line when it has one to
    // itself. A comment next to it stays. Returns where the removal ends.
    private int Remove(NanoJsonProperty property, int keptEnd, int floor, List<Splice> splices)
    {
        int start = property.Key.Start;
        int end = property.Value.End;
        int next = SkipTrivia(end);
        bool hasNextComma = _source[next] == ',';
        if (!hasNextComma)
        {
            // It is written last, so the comma to remove is the one after the last property that stays.
            int previous = SkipTrivia(keptEnd);
            if (previous < start && _source[previous] == ',')
            {
                splices.Add(new Splice(previous, previous + 1, string.Empty));
                floor = Math.Max(floor, previous + 1);
            }
        }

        bool commentInside =
            _source.AsSpan(property.Key.End, property.Value.Start - property.Key.End).IndexOf('/') >= 0;
        bool commentBeforeComma = hasNextComma && _source.AsSpan(end, next - end).IndexOf('/') >= 0;
        if (commentInside || commentBeforeComma)
        {
            int colon = SkipTrivia(property.Key.End);
            var kept = new StringBuilder()
                .Append(_source, property.Key.End, colon - property.Key.End)
                .Append(_source, colon + 1, property.Value.Start - colon - 1);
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

    private void Append(ObjectChanges changes, List<NanoJsonProperty> members, int from, List<Splice> splices)
    {
        int open = changes.Container.Start + 1;
        var text = new StringBuilder();
        if (members.Count == 0)
        {
            for (int i = from; i < changes.Added.Count; i++)
            {
                (string name, string json) = changes.Added[i];
                text.Append(i > from ? ", " : string.Empty).Append(name).Append(": ").Append(json);
            }

            splices.Add(new Splice(open, open, text.ToString()));
            return;
        }

        NanoJsonProperty last = members[members.Count - 1];
        string between = _source.Substring(last.Key.End, last.Value.Start - last.Key.End);
        if (between.AsSpan().IndexOf('/') >= 0)
        {
            between = ": ";
        }

        int leadStart = last.Key.Start;
        while (leadStart > open && _source[leadStart - 1] is ' ' or '\t' or '\r' or '\n')
        {
            leadStart--;
        }

        for (int i = from; i < changes.Added.Count; i++)
        {
            (string name, string json) = changes.Added[i];
            text.Append(',')
                .Append(_source, leadStart, last.Key.Start - leadStart)
                .Append(name)
                .Append(between)
                .Append(json);
        }

        splices.Add(new Splice(last.Value.End, last.Value.End, text.ToString()));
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

    private ObjectChanges Changes(NanoJsonValue container)
    {
        if (container.Type != NanoJsonType.Object)
        {
            throw new ArgumentException("The value is not a JSON object.", nameof(container));
        }

        if (!_objects.TryGetValue(container.Start, out ObjectChanges? changes))
        {
            changes = new ObjectChanges(container);
            _objects.Add(container.Start, changes);
        }

        return changes;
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

    private sealed class ObjectChanges
    {
        public ObjectChanges(NanoJsonValue container)
        {
            Container = container;
        }

        public NanoJsonValue Container { get; }
        public HashSet<int> Removed { get; } = [];
        public List<(string Name, string Json)> Added { get; } = [];
    }
}
