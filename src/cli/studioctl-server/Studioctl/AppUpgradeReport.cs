using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Studioctl;

/// <summary>One entry per planned path and one per decision the caller still needs to make.</summary>
internal sealed record AppUpgradeReport(
    string Kind,
    string Outcome,
    string SourceVersion,
    string TargetVersion,
    bool DryRun,
    bool Staged,
    IReadOnlyList<AppUpgradeReport.Change> Changes,
    IReadOnlyList<AppUpgradeReport.Issue> Findings,
    IReadOnlyList<string> BlockedBy,
    bool Retry
)
{
    internal sealed record Change(
        string Path,
        string Operation,
        bool Applied,
        bool Staged,
        IReadOnlyList<string> Steps
    );

    internal sealed record Issue(
        string StepId,
        string Code,
        string Kind,
        string Message,
        IReadOnlyList<Location> Evidence
    );

    internal sealed record Location(string Path, int? Line, string? Symbol);

    public static AppUpgradeReport From(
        AppUpgradeRequest request,
        UpgradeOutcome outcome,
        UpgradePlan? plan,
        UpgradeStep? stagingStep,
        Finding? problem,
        IReadOnlySet<AppPath>? applied
    )
    {
        var steps = plan?.Steps ?? [];
        var byId = steps.ToDictionary(step => step.Id, StringComparer.Ordinal);
        var blockedBy = steps.SelectMany(step => step.BlockedBy).Distinct(StringComparer.Ordinal).ToArray();
        var staged = stagingStep
            ?.Findings.Where(f => f.Code == "git.staged")
            .SelectMany(f => f.Evidence)
            .Select(e => e.Path)
            .ToHashSet();
        var changes = (plan?.Changes ?? [])
            .Select(change => new Change(
                change.Path.Value,
                change.Operation.ToString(),
                applied?.Contains(change.Path) == true,
                staged?.Contains(change.Path) == true,
                [.. change.ChangedBy.SelectMany(id => Labels(byId[id], plan?.Target)).Distinct(StringComparer.Ordinal)]
            ))
            .ToArray();
        var findings = steps
            .Where(step => step.Id != "upgrade.blocked")
            .SelectMany(step => step.Findings.Select(finding => (Step: step.Id, Finding: finding)));
        if (problem is not null)
            findings = findings.Prepend((stagingStep?.Id ?? "", problem));

        return new(
            request.Kind ?? "",
            outcome.ToString(),
            VersionOf(plan?.Source, request.Kind) ?? "",
            TargetVersionOf(plan?.Target, request.Kind),
            request.DryRun,
            changes.Length > 0 && changes.All(change => change.Staged),
            changes,
            [.. Issues(findings, blockedBy)],
            blockedBy,
            outcome == UpgradeOutcome.Manual && plan?.HasBlockedMigrations == true
        );
    }

    private static IEnumerable<Issue> Issues(
        IEnumerable<(string Step, Finding Finding)> findings,
        IReadOnlyList<string> blockedBy
    ) =>
        findings
            .Where(item =>
                item.Finding.NeedsReview
                || item.Finding.Kind is FindingKind.Failed or FindingKind.Manual or FindingKind.Warning
            )
            .GroupBy(item =>
                (
                    item.Finding.Code,
                    Kind: item.Finding.NeedsReview ? FindingKind.Warning : item.Finding.Kind,
                    item.Finding.Message
                )
            )
            .Select(group => new Issue(
                group.Select(item => item.Step).FirstOrDefault(id => blockedBy.Contains(id)) ?? group.First().Step,
                group.Key.Code,
                group.Key.Kind.ToString(),
                group.Key.Message,
                [
                    .. group
                        .SelectMany(item => item.Finding.Evidence)
                        .Distinct()
                        .Select(e => new Location(
                            e.Path.Value,
                            e.Line > 0 ? e.Line : null,
                            e.Symbol.Length > 0 ? e.Symbol : null
                        )),
                ]
            ));

    private static IEnumerable<string> Labels(UpgradeStep step, AppDescription? target)
    {
        if (step.Id == "project.dockerfile")
            return [".NET base images"];
        if (step.Id != "project.framework")
            return [step.Name];

        return step
            .Findings.Where(f => f.Kind == FindingKind.Changed)
            .Select(f =>
                f.Code switch
                {
                    "project.frameworkMoved" => target?.TargetFramework ?? "Target framework",
                    "project.packageFloor" => "Altinn.App packages",
                    "project.sourceReferences" => "Studio project references",
                    "project.ignoredWarnings" => "Compiler warnings",
                    _ => step.Name,
                }
            );
    }

    private static string? VersionOf(AppDescription? app, string? kind)
    {
        if (app is not AppDescription.FormsApp forms)
            return null;
        return kind == UpgradeKinds.FrontendV4 ? forms.FrontendVersion?.Value : forms.LibraryReference?.Version;
    }

    private static string TargetVersionOf(AppDescription? app, string? kind) =>
        kind switch
        {
            UpgradeKinds.FrontendV4 => app is AppDescription.FormsApp { FrontendVersion.Major: 4 } forms
                ? forms.FrontendVersion.Value
                : "4",
            UpgradeKinds.BackendV8 => app is AppDescription.FormsApp.LibraryV8OrEarlier { Library.Major: 8 } v8
                ? v8.Library.Version
                : "8",
            UpgradeKinds.V9 => app is AppDescription.FormsApp.LibraryV9OrLater or AppDescription.FormsApp.Inconsistent
                ? VersionOf(app, kind) ?? "9"
                : "9",
            _ => "",
        };
}
