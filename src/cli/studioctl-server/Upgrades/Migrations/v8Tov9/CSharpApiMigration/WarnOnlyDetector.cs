namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.CSharpApiMigration;

/// <summary>The same guidance can apply to many sites. The ID is independent of wording and source locations.</summary>
internal sealed record ApiAction(string Topic, string Id, string Title);

/// <summary>
/// Each detector that needs a human decision supplies one action and its matches. Keep the summary and
/// warning per match for existing consumers of the step-based response.
/// </summary>
internal static class WarnOnlyDetector
{
    public static MigrationResult Report(ApiAction action, string summary, IEnumerable<CSharpApiMatch> matches) =>
        Build(action, summary, matches, UpgradeMessageStatus.Todo);

    /// <summary>The matched usages still work, so they do not require manual follow-up.</summary>
    public static MigrationResult Advise(ApiAction action, string summary, IEnumerable<CSharpApiMatch> matches) =>
        Build(action, summary, matches, UpgradeMessageStatus.Warning);

    private static MigrationResult Build(
        ApiAction action,
        string summary,
        IEnumerable<CSharpApiMatch> matches,
        UpgradeMessageStatus summaryKind
    )
    {
        var distinct = matches
            .Distinct()
            .OrderBy(static match => match.RelativePath, StringComparer.Ordinal)
            .ThenBy(static match => match.Line)
            .ThenBy(static match => match.Symbol, StringComparer.Ordinal)
            .ToList();

        if (distinct.Count == 0)
        {
            return new MigrationResult();
        }

        var messages = new List<UpgradeMessage>(distinct.Count + 1) { new(summary, summaryKind) };
        messages.WarnRange(distinct.Select(static match => $"{match.Location}: {match.Symbol}"));
        var evidence = distinct
            .Select(static match =>
                UpgradeEvidence.InApp(
                    match.RelativePath,
                    match.OriginalLine,
                    match.SymbolWithoutArguments ?? match.Symbol
                )
            )
            .Distinct()
            .ToList();
        var finding = new UpgradeFinding(
            $"v9.api.{action.Id}",
            action.Topic,
            action.Id,
            string.Empty,
            summaryKind == UpgradeMessageStatus.Todo ? UpgradeSeverity.Manual : UpgradeSeverity.Review,
            action.Title,
            summary,
            evidence
        );
        return new MigrationResult(messages, findings: [finding]);
    }

    /// <summary>Keep distinct actions separate even when a detector reports several under one topic.</summary>
    public static MigrationResult Combine(params MigrationResult[] results) =>
        new MigrationResult(
            [.. results.SelectMany(static result => result.Messages)],
            findings: [.. results.SelectMany(static result => result.Findings)]
        );
}
