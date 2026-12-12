namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

/// <summary>One reason to leave the entire file unchanged. Recipients and order contents are never collected.</summary>
internal sealed record BlockedNotification(CSharpLocation Location, string Symbol, NotificationBlocker Reason)
    : CSharpSite(Location, Symbol);

internal abstract record NotificationBlocker
{
    internal sealed record ExposedClient : NotificationBlocker;

    internal sealed record PartialClass : NotificationBlocker;

    internal sealed record ClientEscapes(string Name) : NotificationBlocker;

    internal sealed record NestedOrder : NotificationBlocker;

    internal sealed record MixedChannels(string Exception) : NotificationBlocker;

    internal sealed record OverlappingCatches : NotificationBlocker;

    internal sealed record EmailRecipientShape : NotificationBlocker;

    internal sealed record SmsRecipientShape : NotificationBlocker;

    internal sealed record OrderArguments : NotificationBlocker;

    internal sealed record OutsideMethod : NotificationBlocker;

    internal sealed record IndirectAwait : NotificationBlocker;

    internal sealed record UnsupportedResultUse : NotificationBlocker;

    internal sealed record NonLocalOrder : NotificationBlocker;

    internal sealed record MissingInitializer : NotificationBlocker;

    internal sealed record UnsupportedInitializer : NotificationBlocker;

    internal sealed record ReadBeyondOrderId : NotificationBlocker;

    internal sealed record MissingRecipientsOrReference : NotificationBlocker;

    internal sealed record SendTime : NotificationBlocker;

    internal sealed record MissingSubjectOrBody : NotificationBlocker;

    internal sealed record ContentType : NotificationBlocker;

    internal sealed record MissingSenderOrBody : NotificationBlocker;

    internal sealed record NonLocalRecipients : NotificationBlocker;

    internal sealed record Argument(string Name) : NotificationBlocker;

    internal sealed record OrderType(string? Actual, string Expected) : NotificationBlocker;

    internal sealed record OrderRead(string Name) : NotificationBlocker;

    internal sealed record Property(string Name) : NotificationBlocker;

    internal sealed record RecipientCount(int Count) : NotificationBlocker;
}
