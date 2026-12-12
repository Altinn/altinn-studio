using System.Text.Json.Serialization;

namespace Altinn.Studio.StudioctlServer.Upgrades;

/// <summary>One verification and its outcome, including checks that were unavailable or skipped.</summary>
internal sealed record UpgradeCheck(string Name, string Status, string Reason = "")
{
    /// <summary>A stable reason when details of a refused request must remain in the local diagnostic.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Code { get; init; }

    /// <summary>The first unmet prerequisite, even when this check was blocked indirectly.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BlockedBy { get; init; }

    /// <summary>Rules whose changes could not be planned because of this prerequisite.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? BlockedRules { get; init; }
}
