namespace Altinn.Studio.AppUpgrade;

/// <summary>
/// Everything a migration job has to say. Any to-do message means a manual follow-up is required to finish the
/// migration successfully; a warning is something the user should look at; info is an outcome that needs no action.
/// </summary>
internal sealed record MigrationResult(IReadOnlyList<UpgradeMessage> Messages)
{
    /// <summary>A clean run: nothing to report and nothing left for a human.</summary>
    public MigrationResult()
        : this([]) { }

    /// <summary>A known failure before any edits. The proposal is withheld but other checks can still run.</summary>
    internal static MigrationResult Unavailable(string reason) =>
        new([new(reason, UpgradeMessageStatus.Failed)]) { CanContinueAfterFailure = true };

    internal bool CanContinueAfterFailure { get; private init; }

    /// <summary>A batch relative to the inputs read by this rule.</summary>
    public IReadOnlyList<DocumentEdit> Edits { get; init; } = [];

    public MigrationStatus Status
    {
        get
        {
            if (
                Messages.Any(message => message.Status == UpgradeMessageStatus.Failed)
                || Findings.Any(finding => finding.Severity == UpgradeSeverity.Error)
            )
                return MigrationStatus.Failed;
            return RequiresManualFollowUp ? MigrationStatus.Manual : MigrationStatus.Completed;
        }
    }

    /// <summary>Where supplied, these decisions also represent the messages in the structured report.</summary>
    public IReadOnlyList<UpgradeFinding> Findings { get; init; } = [];

    /// <summary>Whether any message is work left for a human.</summary>
    public bool RequiresManualFollowUp =>
        Messages.Any(static message => message.Status == UpgradeMessageStatus.Todo)
        || Findings.Any(finding => finding.Severity == UpgradeSeverity.Manual);

    /// <summary>The warning texts</summary>
    public IReadOnlyList<string> Warnings => TextsOfStatus(UpgradeMessageStatus.Warning);

    /// <summary>The to-do texts</summary>
    public IReadOnlyList<string> Todos => TextsOfStatus(UpgradeMessageStatus.Todo);

    private IReadOnlyList<string> TextsOfStatus(UpgradeMessageStatus status) =>
        [.. Messages.Where(message => message.Status == status).Select(static message => message.Text)];
}

/// <summary>Utility functions for building a migrator's message list.</summary>
internal static class UpgradeMessageListExtensions
{
    public static void Info(this List<UpgradeMessage> messages, string text) =>
        messages.Add(new UpgradeMessage(text, UpgradeMessageStatus.Info));

    public static void Ok(this List<UpgradeMessage> messages, string text) =>
        messages.Add(new UpgradeMessage(text, UpgradeMessageStatus.Ok));

    public static void Warn(this List<UpgradeMessage> messages, string text) =>
        messages.Add(new UpgradeMessage(text, UpgradeMessageStatus.Warning));

    public static void Todo(this List<UpgradeMessage> messages, string text) =>
        messages.Add(new UpgradeMessage(text, UpgradeMessageStatus.Todo));

    public static void WarnRange(this List<UpgradeMessage> messages, IEnumerable<string> texts)
    {
        foreach (var text in texts)
        {
            messages.Warn(text);
        }
    }
}
