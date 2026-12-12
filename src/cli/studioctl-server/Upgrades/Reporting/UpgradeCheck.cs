using System.Text.Json.Serialization;
using Altinn.Studio.Common.Domain;

namespace Altinn.Studio.Cli.Upgrade;

internal enum UpgradeCheckStatus
{
    NotRun,
    Passed,
    Failed,
    Blocked,
    Unavailable,
}

/// <summary>One verification and its outcome, including checks that were unavailable or skipped.</summary>
internal sealed record UpgradeCheck(string Name, UpgradeCheckStatus Status)
{
    /// <summary>A stable reason when details of a refused request must remain in the local diagnostic.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Code { get; init; }

    /// <summary>The unmet prerequisites, including those inherited through blocked rules.</summary>
    public ValueList<string> BlockedBy { get; init; }

    /// <summary>Rules whose changes could not be planned because of this prerequisite.</summary>
    public ValueList<string> BlockedRules { get; init; }
}
