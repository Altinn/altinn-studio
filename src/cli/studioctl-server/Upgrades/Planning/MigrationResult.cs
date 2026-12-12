using System.Collections.Immutable;

namespace Altinn.Studio.StudioctlServer.Upgrades;

/// <summary>
/// An unavailable input rules out publication but permits independent checks on an intact
/// working tree. A failure ends the run. Both yield a failed upgrade to the caller.
/// </summary>
internal enum MigrationStatus
{
    Completed,
    Manual,
    Unavailable,
    Failed,
}

/// <summary>One rule's decisions and proposed edits, captured before publication.</summary>
internal sealed class MigrationResult
{
    public MigrationResult(
        IReadOnlyList<UpgradeMessage>? messages = null,
        IReadOnlyList<UpgradeFinding>? findings = null,
        IReadOnlyList<DocumentEdit>? edits = null
    )
    {
        Messages = messages?.ToImmutableArray() ?? [];
        Findings = findings?.ToImmutableArray() ?? [];
        Edits = edits?.ToImmutableArray() ?? [];
        Status = Outcome(Messages, Findings);
        if (Status == MigrationStatus.Failed && Edits.Count != 0)
            throw new InvalidOperationException("A failed migration cannot propose edits.");
    }

    private MigrationResult(string reason, IReadOnlyList<UpgradeFinding> findings)
        : this([new(reason, UpgradeMessageStatus.Failed)], findings) => Status = MigrationStatus.Unavailable;

    internal static MigrationResult Unavailable(string reason, params UpgradeFinding[] findings) =>
        new(reason, findings);

    // Several decisions may share one edit batch. Keep each decision visible to callers.
    internal IReadOnlyList<UpgradeStep> Parts { get; init; } = [];
    public MigrationStatus Status { get; }
    public IReadOnlyList<UpgradeMessage> Messages { get; }
    public IReadOnlyList<UpgradeFinding> Findings { get; }
    public IReadOnlyList<DocumentEdit> Edits { get; }

    // Some deleted documents leave a now-unused parent folder. Do not prune siblings, even
    // when empty. The journal records which of the proposed folders actually disappeared.
    internal IReadOnlyList<string> RetireIfEmpty { get; private init; } = [];

    internal MigrationResult WithEdits(IReadOnlyList<DocumentEdit> edits, IReadOnlyList<string>? retireIfEmpty = null)
    {
        if (edits.Count == 0)
            return this;
        if (Edits.Count != 0 || Status is MigrationStatus.Unavailable or MigrationStatus.Failed)
            throw new InvalidOperationException("Only a successful plan without an edit batch can accept edits.");
        return new MigrationResult(Messages, Findings, edits)
        {
            Parts = Parts,
            RetireIfEmpty = retireIfEmpty?.ToImmutableArray() ?? [],
        };
    }

    // Keep the compatibility mapping for older text-producing rules at their boundary.
    // A structured decision can require manual work or fail without producing a message.
    private static MigrationStatus Outcome(
        IReadOnlyList<UpgradeMessage> messages,
        IReadOnlyList<UpgradeFinding> findings
    )
    {
        if (
            findings.Any(f => f.Disposition == UpgradeDisposition.Failed || f.Severity == UpgradeSeverity.Error)
            || messages.Any(m => m.Status == UpgradeMessageStatus.Failed)
        )
            return MigrationStatus.Failed;
        if (
            findings.Any(f => f.Disposition == UpgradeDisposition.Manual || f.Severity == UpgradeSeverity.Manual)
            || messages.Any(m => m.Status == UpgradeMessageStatus.Todo)
        )
            return MigrationStatus.Manual;
        return MigrationStatus.Completed;
    }

    public bool RequiresManualFollowUp => Status == MigrationStatus.Manual;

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
