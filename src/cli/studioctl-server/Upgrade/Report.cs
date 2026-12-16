using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>How a migration, or a stage of the engine, ended.</summary>
internal enum StepStatus
{
    /// <summary>It ran, and its changes are kept.</summary>
    Completed,

    /// <summary>It ran and its changes are kept, and it left something for a person to do.</summary>
    Manual,

    /// <summary>Something it waits for did not complete, or a file it declared cannot be read. Nothing it did is kept.</summary>
    Blocked,

    /// <summary>It could not do what it set out to do. Nothing it did is kept.</summary>
    Failed,
}

/// <summary>What one migration, or one stage of the engine, found and changed.</summary>
internal sealed record UpgradeStep(
    string Id,
    string Name,
    StepStatus Status,
    ValueList<Finding> Findings,
    ValueList<AppPath> ChangedFiles = default,
    ValueList<string> BlockedBy = default,
    string CleanMessage = "No changes"
);

internal enum UpgradeProgressState
{
    Started,
    Completed,
    Manual,
    Skipped,
    Blocked,
    Failed,

    /// <summary>The host stopped the stage because cancellation was requested.</summary>
    Cancelled,
}

/// <summary>
/// What a host hears while an upgrade is planned: that a migration or a stage started, and then how it ended, with
/// its step when it has one.
/// </summary>
internal sealed record UpgradeProgress(string Id, string Name, UpgradeProgressState State, UpgradeStep? Step = null);

/// <summary>
/// Tells the host what happens as it happens, and keeps the steps. Migrations end in the order they happen to run in.
/// The steps are in the order the upgrade lists them.
/// </summary>
internal sealed class Report(Action<UpgradeProgress>? observe = null)
{
    private readonly Lock _lock = new();
    private readonly SortedDictionary<int, UpgradeStep> _steps = [];

    public ValueList<UpgradeStep> Steps
    {
        get
        {
            lock (_lock)
                return [.. _steps.Values];
        }
    }

    public void Started(string id, string name) => Tell(new UpgradeProgress(id, name, UpgradeProgressState.Started));

    /// <summary>Ends something that has nothing to say.</summary>
    public void Ended(string id, string name, UpgradeProgressState state) => Tell(new UpgradeProgress(id, name, state));

    /// <summary>
    /// Ends something with its step, which takes the place given among the steps. A derived value that is worked
    /// out again takes its place again.
    /// </summary>
    public void Ended(int place, UpgradeStep step)
    {
        var state = step.Status switch
        {
            StepStatus.Failed => UpgradeProgressState.Failed,
            StepStatus.Blocked => UpgradeProgressState.Blocked,
            StepStatus.Manual => UpgradeProgressState.Manual,
            _ when step.ChangedFiles.Count == 0 && step.Findings.All(f => f.Kind == FindingKind.Unchanged) =>
                UpgradeProgressState.Skipped,
            _ => UpgradeProgressState.Completed,
        };
        lock (_lock)
            _steps[place] = step;
        Tell(new UpgradeProgress(step.Id, step.Name, state, step));
    }

    /// <summary>
    /// Ends something that has a place among the steps and nothing to say this time. A step it had from an earlier
    /// time is gone.
    /// </summary>
    public void EndedWithNothingToSay(int place, string id, string name)
    {
        lock (_lock)
            _steps.Remove(place);
        Tell(new UpgradeProgress(id, name, UpgradeProgressState.Completed));
    }

    private void Tell(UpgradeProgress progress)
    {
        if (observe is null)
            return;
        lock (_lock)
            observe(progress);
    }
}
