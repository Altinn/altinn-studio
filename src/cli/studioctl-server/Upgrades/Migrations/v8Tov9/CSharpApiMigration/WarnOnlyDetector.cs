using Altinn.Studio.Common.Domain;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

/// <summary>
/// Each detector reports one decision per action. A usage is evidence for that decision,
/// even when the local CLI shows a separate warning for every occurrence.
/// </summary>
internal static class WarnOnlyDetector
{
    public static MigrationResult Report(ApiAction action, IEnumerable<CSharpApiMatch> matches) =>
        Build(action, matches, UpgradeSeverity.Manual, UpgradeDisposition.Manual);

    /// <summary>The matched usages still work, so they do not require manual follow-up.</summary>
    public static MigrationResult Advise(ApiAction action, IEnumerable<CSharpApiMatch> matches) =>
        Build(action, matches, UpgradeSeverity.Review, UpgradeDisposition.Advisory);

    private static MigrationResult Build(
        ApiAction action,
        IEnumerable<CSharpApiMatch> matches,
        UpgradeSeverity severity,
        UpgradeDisposition disposition
    )
    {
        ValueList<CSharpApiMatch> sites = [.. matches.Distinct()];
        if (sites.Count == 0)
            return new MigrationResult();

        // Different local calls can map to one source site. Only the original location and
        // the API symbol belong in durable evidence. Arguments stay in the in-memory detail.
        var evidence = sites
            .Select(static site => UpgradeEvidence.InApp(site.RelativePath, site.OriginalLine, site.Symbol))
            .Distinct()
            .OrderBy(static site => site.Path, StringComparer.Ordinal)
            .ThenBy(static site => site.Line)
            .ThenBy(static site => site.Symbol, StringComparer.Ordinal)
            .ToList();
        var finding = UpgradeFinding.Decision(
            $"v9.api.{action.Id}",
            action.Topic,
            action.Id,
            severity,
            disposition,
            evidence
        ) with
        {
            Detail = new RemovedApiSites(sites),
        };
        return new MigrationResult(findings: [finding]);
    }

    /// <summary>Keep distinct actions separate even when a detector reports several under one topic.</summary>
    public static MigrationResult Combine(params MigrationResult[] results) =>
        new(findings: [.. results.SelectMany(static result => result.Findings)]);
}
