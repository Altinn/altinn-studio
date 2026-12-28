using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>How planning an upgrade ended.</summary>
internal enum UpgradeOutcome
{
    /// <summary>Every migration completed. Applying the plan upgrades the app.</summary>
    Completed,

    /// <summary>Applying the plan does what could be done, and a person has to do the rest.</summary>
    Manual,

    /// <summary>The upgrade did not start, and the plan says why.</summary>
    Refused,

    /// <summary>The upgrade does not take this app, and the plan says why. No migration ran.</summary>
    Unsupported,

    /// <summary>The upgrade could not be planned. Nothing can be applied.</summary>
    Failed,
}

/// <summary>What applying a plan does to a file.</summary>
internal enum FileOperation
{
    Create,
    Replace,
    Delete,
}

/// <summary>One file that applying a plan changes, and the migrations that changed it, in order.</summary>
internal sealed record FileChange(AppPath Path, FileOperation Operation, ValueList<string> ChangedBy);

/// <summary>
/// What an upgrade found and what it would change. The app's folder is as it was until <see cref="Apply"/>.
/// </summary>
internal sealed class UpgradePlan
{
    private readonly ValueList<FileWrite> _writes;
    private Checkout? _checkout;

    internal UpgradePlan(
        UpgradeOutcome outcome,
        Finding? problem,
        ValueList<UpgradeStep> steps,
        Checkout? checkout = null,
        ValueList<(FileChange Change, FileWrite Write)> changes = default
    )
    {
        Outcome = outcome;
        Problem = problem;
        Steps = steps;
        Changes = [.. changes.Select(change => change.Change)];
        _writes = [.. changes.Select(change => change.Write)];
        _checkout = checkout;
    }

    public UpgradeOutcome Outcome { get; }

    /// <summary>The app as read, when available, and as it would be after applying a verified plan.</summary>
    public AppDescription? Source { get; init; }
    public AppDescription? Target { get; init; }

    /// <summary>Why the upgrade was refused or failed, when no step says it.</summary>
    public Finding? Problem { get; }

    /// <summary>One step for each migration, in the order the upgrade lists them.</summary>
    public ValueList<UpgradeStep> Steps { get; }

    public ValueList<FileChange> Changes { get; }

    public bool CanApply => _checkout is not null;

    public bool HasBlockedMigrations => Steps.Any(step => step.Status == StepStatus.Blocked);

    /// <summary>
    /// Writes the changes to the app's folder, once. Every file is checked before the first is written. A failure
    /// after that stops the writing and leaves the files already written.
    /// </summary>
    public void Apply(Action<AppPath>? applied = null, CancellationToken token = default)
    {
        var checkout = _checkout ?? throw new InvalidOperationException("The plan has nothing to apply.");
        _checkout = null;
        checkout.Apply(_writes, applied, token);
    }
}
