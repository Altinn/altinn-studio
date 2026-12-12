using System.Text.Json.Nodes;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingRules;

/// <summary>
/// The layout's on-disk marker is deliberately invalid JSON so a partial conversion cannot run
/// unnoticed. Keep the spelling compatible with files produced by an earlier upgrade.
/// </summary>
internal static class ManualRuleMarker
{
    private const string Comment = "MANUAL CONVERSION REQUIRED";
    private const string Token = "MANUAL_CONVERSION_REQUIRED";
    private const string PlaceholderPrefix = "__" + Token + "_";
    private const string PlaceholderSuffix = "__";
    private const string SourceProperty = "_conversionFailureInfo";

    internal static bool IsPresent(string text) => text.Contains(Comment, StringComparison.Ordinal);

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
            output.Add($"{indent}/* TODO: {Comment} for legacy rule '{ruleId}'.");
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
