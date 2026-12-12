using System.Text.Json.Serialization;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.Models;

/// <summary>
/// Represents a conditional rendering rule from RuleConfiguration.json
/// </summary>
internal class ConditionalRenderingRule
{
    [JsonPropertyName("selectedFunction")]
    public string? SelectedFunction { get; set; }

    [JsonPropertyName("inputParams")]
    [JsonConverter(typeof(EmptyStringToNullDictionaryConverter))]
    public Dictionary<string, string>? InputParams { get; set; }

    [JsonPropertyName("selectedAction")]
    public string? SelectedAction { get; set; }

    [JsonPropertyName("selectedFields")]
    public Dictionary<string, string>? SelectedFields { get; set; }

    // A repeated group's field contains index placeholders. Its layout component does not.
    internal IEnumerable<string> ComponentIds() =>
        SelectedFields?.Values.Select(field =>
            field.Replace("[{0}]", "").Replace("[{1}]", "").Replace("{0}", "").Replace("{1}", "")
        )
        ?? [];

    [JsonPropertyName("repeatingGroup")]
    public RepeatingGroupConfig? RepeatingGroup { get; set; }
}

/// <summary>
/// Configuration for repeating groups in conditional rendering
/// </summary>
internal class RepeatingGroupConfig
{
    [JsonPropertyName("groupId")]
    public string? GroupId { get; set; }

    [JsonPropertyName("childGroupId")]
    public string? ChildGroupId { get; set; }
}
