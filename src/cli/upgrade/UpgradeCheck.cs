namespace Altinn.Studio.Cli.Upgrade;

/// <summary>One verification and its outcome, including checks that were unavailable or skipped.</summary>
public sealed record UpgradeCheck(string Name, string Status, string Reason = "");
