namespace Altinn.Studio.Cli.Upgrade;

internal sealed record UpgradeCheck(string Name, string Status, string Reason = "");
