namespace Altinn.Studio.Cli.Upgrade;

internal enum UpgradeProgressState
{
    Started,
    Completed,
    Manual,
    Skipped,
    Blocked,
    Unavailable,
    Failed,
    Cancelled,
}

/// <summary>
/// Live progress notification for one upgrade step or lifecycle stage. Subscribers receive a
/// <see cref="UpgradeProgressState.Started"/> event followed by one terminal event carrying any
/// resulting <see cref="UpgradeStep"/>.
/// </summary>
internal sealed record UpgradeProgress(
    string Id,
    string Name,
    UpgradeProgressState State,
    UpgradeStep? Step = null,
    IReadOnlyList<string>? BlockedBy = null
);
