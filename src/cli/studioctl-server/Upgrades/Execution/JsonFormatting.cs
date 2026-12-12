using System.Text;
using System.Text.Json;

namespace Altinn.Studio.StudioctlServer.Upgrades;

/// <summary>
/// Preserve compact sections of the supplied document when a serializer reformats the whole file.
/// Work against the actual input, including local edits. No Git checkout or previous commit is needed.
/// </summary>
internal static class JsonFormatting
{
    // More than two three-line contexts separates the sections in the usual Git diff.
    private const int Context = 7;

    internal static string Preserve(string source, string proposed)
    {
        if (source == proposed)
            return proposed;
        var before = source.Split('\n');
        var after = proposed.Split('\n');
        if (before.Length <= Context || after.Length <= Context)
            return proposed;

        // Only align unique, identical runs in source order.
        var positions = new Dictionary<Window, int>();
        for (var i = 0; i <= before.Length - Context; i++)
        {
            var key = new Window(before, i);
            if (!positions.TryAdd(key, i))
                positions[key] = -1;
        }

        var output = new StringBuilder(proposed.Length);
        var oldStart = 0;
        var newStart = 0;
        var line = 0;
        while (line <= after.Length - Context)
        {
            if (!positions.TryGetValue(new Window(after, line), out var match) || match < oldStart)
            {
                line++;
                continue;
            }

            AppendSection(match, line);
            for (var i = 0; i < Context; i++)
                output.Append(after[line + i]).Append('\n');
            oldStart = match + Context;
            newStart = line + Context;
            line += Context;
        }

        if (oldStart == 0)
            return proposed;
        AppendSection(before.Length, after.Length);
        var restored = output.ToString().TrimEnd('\n');
        // Line alignment is only a hint. Validate every token, including strings, comments,
        // number spelling, duplicate keys and their order before accepting a restoration.
        return restored != proposed && SameTokens(proposed, restored) ? restored : proposed;

        void AppendSection(int oldEnd, int newEnd)
        {
            if (oldStart == oldEnd && newStart == newEnd)
                return;
            var original = string.Join('\n', before, oldStart, oldEnd - oldStart);
            var updated = string.Join('\n', after, newStart, newEnd - newStart);
            var keep = original != updated && WithoutSpaces(original).SequenceEqual(WithoutSpaces(updated));
            if (keep ? oldStart != oldEnd : newStart != newEnd)
                output.Append(keep ? original : updated).Append('\n');
        }
    }

    private static IEnumerable<char> WithoutSpaces(string text) =>
        text.Where(c => c is not (' ' or '\t' or '\n' or '\r'));

    private readonly record struct Window(string[] Lines, int Start)
    {
        private ReadOnlySpan<string> Content => Lines.AsSpan(Start, Context);

        public bool Equals(Window other) => Content.SequenceEqual(other.Content);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            foreach (var line in Content)
                hash.Add(line, StringComparer.Ordinal);
            return hash.ToHashCode();
        }
    }

    private static bool SameTokens(string expected, string actual)
    {
        var options = new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Allow };
        var a = new Utf8JsonReader(Encoding.UTF8.GetBytes(expected), options);
        var b = new Utf8JsonReader(Encoding.UTF8.GetBytes(actual), options);
        try
        {
            while (a.Read())
                if (!b.Read() || a.TokenType != b.TokenType || !a.ValueSpan.SequenceEqual(b.ValueSpan))
                    return false;
            return !b.Read();
        }
        catch (JsonException)
        {
            // Layouts may intentionally contain an unfinished manual conversion.
            return false;
        }
    }
}
