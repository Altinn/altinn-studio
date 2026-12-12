using System.Text.Json.Serialization;

namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.RuleConfiguration.Models;

/// <summary>
/// Root structure of RuleConfiguration.json
/// </summary>
internal class RuleConfigurationModel
{
    [JsonPropertyName("data")]
    public RuleConfigurationData? Data { get; set; }
}

/// <summary>
/// Data section containing rule connections and conditional rendering
/// </summary>
internal class RuleConfigurationData
{
    [JsonPropertyName("ruleConnection")]
    public Dictionary<string, DataProcessingRule>? RuleConnection { get; set; }

    [JsonPropertyName("conditionalRendering")]
    public Dictionary<string, ConditionalRenderingRule>? ConditionalRendering { get; set; }
}
