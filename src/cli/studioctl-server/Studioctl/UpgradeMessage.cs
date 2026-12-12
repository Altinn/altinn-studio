namespace Altinn.Studio.StudioctlServer.Studioctl;

/// <summary>Presentation of one rule or check for the original command response.</summary>
internal sealed record RenderedUpgradeStep(string RuleId, string Name, IReadOnlyList<UpgradeMessage> Messages);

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
    /// The migration failed and its candidate cannot be applied.
    /// </summary>
    Failed,
}

/// <summary>One reported message: a single line of text plus why it is being shown.</summary>
internal sealed record UpgradeMessage(string Text, UpgradeMessageStatus Status);
