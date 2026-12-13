using System.Text.Json;
using System.Text.Json.Nodes;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingRules;

/// <summary>
/// The layout's on-disk marker is deliberately invalid JSON so a partial conversion cannot run
/// unnoticed. Keep the spelling compatible with files produced by an earlier upgrade.
/// </summary>
internal static class ManualRuleMarker
{
    private const string Comment = "MANUAL CONVERSION REQUIRED";
    private const string Header = "/* TODO: " + Comment + " for legacy rule '";
    private const string HeaderEnd = "'.";
    private const string Token = "MANUAL_CONVERSION_REQUIRED";
    private const string PlaceholderPrefix = "__" + Token + "_";
    private const string PlaceholderSuffix = "__";
    private const string SourceProperty = "_conversionFailureInfo";

    internal static bool IsPresent(string text) => text.Contains(Comment, StringComparison.Ordinal);

    /// <summary>
    /// Recover only the component and rule identities. The temporary JSON is never a migration input.
    /// A partial marker or a second syntax error leaves the page unavailable for rule analysis.
    /// </summary>
    internal static MarkedPage? Inspect(string text)
    {
        var lines = text.Split('\n');
        int markers = 0;
        int i = 0;
        while (i < lines.Length)
        {
            var header = lines[i++].Trim();
            if (!header.StartsWith(Header, StringComparison.Ordinal))
                continue;
            if (
                !header.EndsWith(HeaderEnd, StringComparison.Ordinal)
                || header.Length <= Header.Length + HeaderEnd.Length
            )
                return null;

            var rule = header[Header.Length..^HeaderEnd.Length];
            int close = Array.FindIndex(lines, i, line => line.Trim() == "*/");
            if (close < 0 || close + 1 >= lines.Length)
                return null;
            i = close + 1;
            if (lines[i].Trim().TrimEnd(',') is not (Token or "\"hidden\": " + Token))
                return null;

            // Render copied the escaped id directly from the JSON placeholder.
            var placeholder = "\"" + PlaceholderPrefix + rule + PlaceholderSuffix + "\"";
            lines[i] = lines[i].Replace(Token, placeholder, StringComparison.Ordinal);
            markers++;
            i++;
        }
        if (markers == 0)
            return null;

        try
        {
            var root = LayoutMigrationWorkspace.ParsePage(string.Join('\n', lines));
            if (root is null)
                return null;

            var ids = new HashSet<string>(StringComparer.Ordinal);
            var sites = new List<(string Rule, string Component)>();
            foreach (var (id, component) in LayoutFileManager.Components(root))
            {
                ids.Add(id);
                foreach (var rule in RuleIds(component["hidden"]))
                    sites.Add((rule, id));
            }
            return sites.Count == markers ? new MarkedPage(ids, sites) : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static IEnumerable<string> RuleIds(JsonNode? hidden)
    {
        if (
            hidden is JsonValue value
            && value.TryGetValue<string>(out var marker)
            && marker.StartsWith(PlaceholderPrefix, StringComparison.Ordinal)
            && marker.EndsWith(PlaceholderSuffix, StringComparison.Ordinal)
            && marker.Length > PlaceholderPrefix.Length + PlaceholderSuffix.Length
        )
            yield return marker[PlaceholderPrefix.Length..^PlaceholderSuffix.Length];
        else if (
            hidden is JsonArray { Count: > 1 } expression
            && expression[0] is JsonValue op
            && op.TryGetValue<string>(out var operation)
            && operation == "or"
        )
        {
            foreach (var id in expression.Skip(1).SelectMany(RuleIds))
                yield return id;
        }
    }

    internal static JsonValue Placeholder(string ruleId) =>
        JsonValue.Create(PlaceholderPrefix + ruleId + PlaceholderSuffix);

    internal static void AttachSource(JsonNode component, string? ruleJson, string? function)
    {
        var source = string.IsNullOrEmpty(ruleJson) ? "" : $"Rule config: {ruleJson}";
        if (!string.IsNullOrEmpty(function))
        {
            if (source.Length > 0)
                source += " | ";
            source += $"Original JS function: {function}";
        }
        component[SourceProperty] = source;
    }

    // While the document is being edited the marker must remain a valid JSON value.
    // Render it last, either as a hidden property or as an operand in a combined expression.
    internal static string Render(string json)
    {
        if (!json.Contains(PlaceholderPrefix, StringComparison.Ordinal))
            return json;

        var lines = json.Split('\n');
        var output = new List<string>(lines.Length);
        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            var isOperand = trimmed.StartsWith("\"" + PlaceholderPrefix, StringComparison.Ordinal);
            if (!isOperand && !trimmed.StartsWith("\"hidden\": \"" + PlaceholderPrefix, StringComparison.Ordinal))
            {
                output.Add(line);
                continue;
            }

            var start = line.IndexOf(PlaceholderPrefix, StringComparison.Ordinal) + PlaceholderPrefix.Length;
            var end = line.IndexOf(PlaceholderSuffix + "\"", start, StringComparison.Ordinal);
            var ruleId = end > start ? line[start..end] : "unknown";
            var indent = line[..(line.Length - trimmed.Length)];
            output.Add($"{indent}{Header}{ruleId}{HeaderEnd}");
            output.Add($"{indent}   Use {SourceProperty} above to finish the conversion, then remove it.");
            output.Add($"{indent}   Replace {Token} with a valid hidden expression.");
            output.Add(
                $"{indent}   Remove this rule from {LegacyRuleSet.ConfigurationName} before rerunning the upgrade."
            );
            output.Add($"{indent}*/");
            var trailingComma = line.TrimEnd().EndsWith(',') ? "," : "";
            var property = isOperand ? "" : "\"hidden\": ";
            output.Add($"{indent}{property}{Token}{trailingComma}");
        }

        return string.Join("\n", output);
    }
}

internal sealed record MarkedPage(
    IReadOnlySet<string> Components,
    IReadOnlyList<(string Rule, string Component)> Markers
);
