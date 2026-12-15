using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>Only a verified change carries replacement bytes. A blocked decision can coexist with safe edits.</summary>
internal sealed record SettingsEdit(byte[]? Replacement, IReadOnlyList<SettingDecision> Decisions);

// Obsolete switches may require value-dependent advice. Do not retain arbitrary configuration
// values or a node with a reference to the entire source document in a decision.
internal sealed record SettingDecision(string Key, bool Removed, SettingFlag? Flag, int Line);

internal readonly record struct SettingFlag(bool Enabled, string Literal);

/// <summary>
/// All rules for a file see the same input. Locate properties with the JSON reader, splice only whole
/// lines and verify the combined edit against the expected object before releasing any changed bytes.
/// </summary>
internal sealed class AppSettingsDocument
{
    private readonly byte[] _source;
    private readonly JsonObject _root;

    private AppSettingsDocument(byte[] source, JsonObject root)
    {
        _source = source;
        _root = root;
    }

    internal static AppSettingsDocument? Read(byte[] source) =>
        Parse(source) is { } root ? new AppSettingsDocument(source, root) : null;

    internal JsonObject? Section(string name) =>
        _root.FirstOrDefault(p => p.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value as JsonObject;

    private static readonly JsonDocumentOptions _options = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
        AllowDuplicateProperties = false,
    };

    private static JsonObject? Parse(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return Utf8.IsValid(bytes)
                ? JsonNode.Parse(WithoutBom(bytes), documentOptions: _options) as JsonObject
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static ReadOnlySpan<byte> WithoutBom(ReadOnlySpan<byte> bytes) =>
        bytes.StartsWith(Encoding.UTF8.Preamble) ? bytes[Encoding.UTF8.Preamble.Length..] : bytes;

    internal SettingsEdit Remove(IReadOnlySet<string> keys, bool allowTrailingComment = true)
    {
        var json = WithoutBom(_source);
        var matches = Locate(json, keys);
        if (matches.Count == 0)
            return new(null, []);

        var expected = _root.DeepClone().AsObject();
        var decisions = new List<SettingDecision>();
        var removals = new List<Range>();
        Property? previousRemoval = null;
        // .NET configuration keys are case insensitive. Never pick one spelling to remove or
        // remove the nested form beside an equivalent flattened key.
        foreach (var group in matches.GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            var match = group.First();
            if (previousRemoval?.End == match.PreviousEnd)
                match = match with { PreviousEnd = previousRemoval.PreviousEnd };

            var value = _root[match.Section]?[match.Name];
            var remove =
                group.Count() == 1
                && value is not (JsonArray or JsonObject)
                && !_root.Any(p => p.Key.Equals(match.Key, StringComparison.OrdinalIgnoreCase))
                && TryRemoveLine(json, match, removals, allowTrailingComment);
            if (remove)
            {
                previousRemoval = match;
                expected[match.Section]?.AsObject().Remove(match.Name);
            }

            SettingFlag? flag =
                value is JsonValue && bool.TryParse(value.ToString(), out var enabled)
                    ? new SettingFlag(enabled, value.ToJsonString())
                    : null;
            var line = json[..match.Start].Count((byte)'\n') + 1;
            decisions.Add(new SettingDecision(match.Key, remove, flag, line));
        }

        if (removals.Count == 0)
            return new(null, decisions);

        var proposed = Splice(json, removals);
        if (!JsonNode.DeepEquals(expected, Parse(proposed)))
            return new(null, [.. decisions.Select(d => d with { Removed = false })]);
        return new(proposed, decisions);
    }

    private byte[] Splice(ReadOnlySpan<byte> json, List<Range> removals)
    {
        var result = new List<byte>(_source.Length);
        result.AddRange(_source.AsSpan(0, _source.Length - json.Length));
        var start = 0;
        foreach (var removal in removals.OrderBy(range => range.Start.Value))
        {
            result.AddRange(json[start..removal.Start]);
            start = removal.End.Value;
        }
        result.AddRange(json[start..]);
        return result.ToArray();
    }

    private sealed record Property(string Section, string Name, int Start, int End, int PreviousEnd)
    {
        internal string Key => $"{Section}:{Name}";
    }

    private static List<Property> Locate(ReadOnlySpan<byte> json, IReadOnlySet<string> keys)
    {
        var reader = new Utf8JsonReader(
            json,
            new JsonReaderOptions
            {
                AllowTrailingCommas = _options.AllowTrailingCommas,
                CommentHandling = _options.CommentHandling,
            }
        );
        var matches = new List<Property>();
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.PropertyName || reader.CurrentDepth != 1)
                continue;
            var section = reader.GetString() ?? throw new JsonException();
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                reader.Skip();
                continue;
            }

            var previousEnd = -1;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = reader.GetString() ?? throw new JsonException();
                var start = (int)reader.TokenStartIndex;
                reader.Skip();
                var end = (int)reader.BytesConsumed;
                if (keys.Contains($"{section}:{name}"))
                    matches.Add(new Property(section, name, start, end, previousEnd));
                previousEnd = end;
            }
        }
        return matches;
    }

    private static bool TryRemoveLine(
        ReadOnlySpan<byte> json,
        Property property,
        List<Range> removals,
        bool allowTrailingComment
    )
    {
        var start = json[..property.Start].LastIndexOf((byte)'\n') + 1;
        var newline = json[property.End..].IndexOf((byte)'\n');
        if (
            newline < 0
            || !json[start..property.Start].Trim(" \t\r"u8).IsEmpty
            || json[property.Start..property.End].Contains((byte)'\n')
        )
            return false;

        var end = property.End + newline;
        var suffix = json[property.End..end].Trim(" \t\r"u8);
        var hasComma = suffix.StartsWith(","u8);
        if (hasComma)
            suffix = suffix[1..].Trim(" \t\r"u8);
        if (!suffix.IsEmpty && (!allowTrailingComment || !suffix.StartsWith("//"u8)))
            return false;

        // A final property without its own comma takes the separator of the last retained sibling.
        if (!hasComma && property.PreviousEnd >= 0)
        {
            var tail = json[property.PreviousEnd..start];
            var comma = start - tail.TrimStart(" \t\r\n"u8).Length;
            if (comma < start && json[comma] == ',')
                removals.Add(comma..(comma + 1));
        }
        removals.Add(start..(end + 1));
        return true;
    }
}
