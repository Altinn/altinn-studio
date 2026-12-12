namespace Altinn.Studio.Cli.Upgrade;

public sealed record UpgradeCheck(string Name, string Status, string Reason = "");
