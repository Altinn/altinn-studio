namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// Why a message is being shown. Rendering - color, label, layout - is the CLI's job; this only says
/// what the message means.
/// </summary>
internal enum UpgradeMessageStatus
{
    /// <summary>Neutral information, such as a count or a statistic.</summary>
    Info,

    /// <summary>A migration operation was applied, or a check ran and found nothing wrong.</summary>
    Ok,

    /// <summary>A migration that was not needed for this app.</summary>
    Skip,

    /// <summary>Something the user should look at, but the upgrade did what it could.</summary>
    Warning,

    /// <summary>The upgrade could not do this automatically; the user has to finish it by hand.</summary>
    Todo,

    /// <summary>
    /// The step tried and failed. This says nothing about the process exit code - failure is still
    /// decided by the exit codes in the upgrade paths themselves.
    /// </summary>
    Failed,
}

/// <summary>One reported message: a single line of text plus why it is being shown.</summary>
internal sealed record UpgradeMessage(string Text, UpgradeMessageStatus Status);

/// <summary>One migration step and everything it reported, in emission order.</summary>
internal sealed record UpgradeStep(string Name, IReadOnlyList<UpgradeMessage> Messages, bool Structured = false);

/// <summary>
/// Collects the structured result of an upgrade run: every step in the order it began, each with the
/// messages it reported.
/// </summary>
/// <remarks>Not thread-safe: an upgrade run reports its steps and messages sequentially.</remarks>
internal sealed class UpgradeReport
{
    private readonly List<StepState> _steps = [];

    public Action<string>? PhaseStarted { get; init; }
    public UpgradeCheck Analysis { get; set; } = new("analysis", "not run");
    public UpgradeCheck Restore { get; set; } = new("restore", "not run");
    public bool CanApply { get; set; } = true;

    /// <summary>The observer sees each activity as soon as it begins, before it reports any messages.</summary>
    public Action<string>? StepStarted { get; init; }

    /// <summary>Structured decisions from migrated steps, in their original order.</summary>
    public IReadOnlyList<UpgradeFinding> Findings => [.. _steps.SelectMany(step => step.Findings)];

    /// <summary>Steps, in the order they began.</summary>
    public IReadOnlyList<UpgradeStep> Steps =>
        [.. _steps.Select(step => new UpgradeStep(step.Name, [.. step.Messages], step.Structured))];

    public bool HasManualWork => _steps.Any(s => s.Messages.Any(m => m.Status == UpgradeMessageStatus.Todo));

    public bool HasSteps => _steps.Count > 0;

    /// <summary>
    /// The step messages are being collected on - the one begun last - or <c>null</c> before the first
    /// <see cref="BeginStep"/>. Steps run one after another, so the newest is always the open one.
    /// </summary>
    internal StepState? CurrentStep => _steps.Count > 0 ? _steps[^1] : null;

    /// <summary>Starts a step and adds it to the report, making it the <see cref="CurrentStep"/>.</summary>
    internal void BeginStep(string name)
    {
        _steps.Add(new StepState(name));
        StepStarted?.Invoke(name);
    }

    /// <summary>The mutable backing of one step.</summary>
    internal sealed class StepState(string name)
    {
        internal string Name { get; } = name;

        internal List<UpgradeMessage> Messages { get; } = [];

        internal IReadOnlyList<UpgradeFinding> Findings { get; private set; } = [];

        internal bool Structured { get; private set; }

        internal void Add(string text, UpgradeMessageStatus status)
        {
            Messages.Add(new UpgradeMessage(text, status));
            // A later message (for instance a failure) still needs the legacy renderer.
            Structured = false;
        }

        /// <summary>Marks this step's legacy messages as fully represented by the supplied findings.</summary>
        internal void Describe(IReadOnlyList<UpgradeFinding> findings)
        {
            Findings = findings;
            Structured = findings.Count > 0;
        }
    }
}
