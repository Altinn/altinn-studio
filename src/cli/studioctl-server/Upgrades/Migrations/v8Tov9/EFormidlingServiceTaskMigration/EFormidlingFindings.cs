using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.EFormidlingServiceTaskMigration;

internal static class EFormidlingEvidence
{
    public const string GateKey = "AppSettings:EnableEFormidling";

    public static UpgradeEvidence Metadata(string? property = null) =>
        new(AppPaths.Metadata, 0, property is null ? "eFormidling" : $"eFormidling.{property}");

    public static UpgradeEvidence Gate(string file, int line = 0) =>
        UpgradeEvidence.InApp(Path.GetFileName(file), line, GateKey);
}

internal sealed record EFormidlingFields(ValueList<string> Names) : UpgradeDetail;

// Raw JSON values are only available to the local presentation layer.
internal sealed record EFormidlingValue(string Json) : UpgradeDetail;

internal sealed record EFormidlingServiceId(string Id) : UpgradeDetail;

internal sealed record UnmappedEnvironment(string Name, bool Enabled) : UpgradeDetail;

internal sealed record EFormidlingTask(string Id, string Anchor) : UpgradeDetail;

internal sealed record EFormidlingInsertionFailure(string CauseCode) : UpgradeDetail;

internal enum RetainedEFormidlingSetting
{
    MetadataBlock,
    EnablementFlag,
}

// With no parser error, the setting shared a line with content the editor had to preserve.
internal sealed record EFormidlingCleanupIssue(RetainedEFormidlingSetting Setting, ProcessReadFailure? Failure = null)
    : UpgradeDetail;
