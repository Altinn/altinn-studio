using System.Text;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// Transitional helper for v8-to-v9 rules that still re-serialize JSON with <c>System.Text.Json</c>.
/// A serializer can expand hundreds of untouched lines for one changed field; this reuses the working
/// file's spacing between corresponding tokens. New and refactored rules should use domain writers in
/// <c>Altinn.Studio.Common</c> instead, and this class will be removed once all callers migrate.
/// </summary>
internal static class JsonFormatting
{
    internal static string Preserve(string source, string proposed)
    {
        if (source == proposed)
            return proposed;
        using var before = new NanoJsonReader(allowComments: true, allowTrailingCommas: true);
        using var after = new NanoJsonReader(allowComments: true, allowTrailingCommas: true);
        // A manual conversion marker deliberately produces invalid JSON. Duplicate keys
        // also prevent matching a value to an unambiguous source.
        if (!before.TryRead(source, out var original, out _) || !after.TryRead(proposed, out var updated, out _))
            return proposed;

        var spacing = new Spacing(source, proposed);
        spacing.Visit(original, updated);
        return spacing.Finish();
    }

    private sealed class Spacing(string source, string proposed)
    {
        private StringBuilder? _output;
        private int _position;

        internal string Finish() => _output?.Append(proposed.AsSpan(_position)).ToString() ?? proposed;

        internal void Visit(NanoJsonValue before, NanoJsonValue after)
        {
            if (before.Type != after.Type || before.RawSpan.SequenceEqual(after.RawSpan))
                return;

            if (after.Type == NanoJsonType.Array)
                VisitArray(before, after);
            else if (after.Type == NanoJsonType.Object)
                VisitObject(before, after);
        }

        private void VisitArray(NanoJsonValue before, NanoJsonValue after)
        {
            var oldStart = before.Start + 1;
            var newStart = after.Start + 1;
            var items = before.EnumerateArray();
            foreach (var item in after.EnumerateArray())
            {
                if (!items.MoveNext())
                    return;
                if (before.Count == after.Count)
                    CopySpacing(oldStart, items.Current.Start, newStart, item.Start);
                Visit(items.Current, item);
                oldStart = items.Current.End;
                newStart = item.End;
            }
            if (before.Count == after.Count)
                CopySpacing(oldStart, before.End - 1, newStart, after.End - 1);
        }

        private void VisitObject(NanoJsonValue before, NanoJsonValue after)
        {
            if (!SameProperties(before, after))
            {
                // Keep the serializer's layout for added, removed and reordered properties.
                // Unchanged children can still keep their own compact representation.
                var values = before.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
                foreach (var property in after.EnumerateObject())
                    if (values.TryGetValue(property.Name, out var original))
                        Visit(original, property.Value);
                return;
            }

            var oldStart = before.Start + 1;
            var newStart = after.Start + 1;
            var properties = before.EnumerateObject();
            foreach (var property in after.EnumerateObject())
            {
                properties.MoveNext();
                var previous = properties.Current;
                CopySpacing(oldStart, previous.Key.Start, newStart, property.Key.Start);
                CopySpacing(previous.Key.End, previous.Value.Start, property.Key.End, property.Value.Start);
                Visit(previous.Value, property.Value);
                oldStart = previous.Value.End;
                newStart = property.Value.End;
            }
            CopySpacing(oldStart, before.End - 1, newStart, after.End - 1);
        }

        private static bool SameProperties(NanoJsonValue before, NanoJsonValue after)
        {
            if (before.Count != after.Count)
                return false;
            var properties = before.EnumerateObject();
            foreach (var property in after.EnumerateObject())
                if (!properties.MoveNext() || !properties.Current.NameSpan.SequenceEqual(property.NameSpan))
                    return false;
            return true;
        }

        private void CopySpacing(int oldStart, int oldEnd, int newStart, int newEnd)
        {
            var original = source.AsSpan(oldStart, oldEnd - oldStart);
            var updated = proposed.AsSpan(newStart, newEnd - newStart);
            // Only whitespace and, between members, the same comma or colon are eligible.
            // Never restore a trailing comma or transfer a comment from another position.
            var separator = original.Trim();
            if (original.SequenceEqual(updated) || separator.Length > 1 || !separator.SequenceEqual(updated.Trim()))
                return;
            _output ??= new StringBuilder(proposed.Length);
            _output.Append(proposed.AsSpan(_position, newStart - _position)).Append(original);
            _position = newEnd;
        }
    }
}
