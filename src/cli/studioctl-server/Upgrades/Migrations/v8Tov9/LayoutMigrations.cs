using Altinn.Studio.Cli.Upgrade.v8Tov9.DatepickerMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.DeprecatedLayoutPropertiesMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.LayoutSetsMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.NavigationButtonsMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingRules;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal sealed record LayoutConversion(MigrationResult Proposal, ValueList<string> RetainedSets);

/// <summary>Each conversion decides which legacy sources it still needs. Cleanup requires both decisions.</summary>
internal sealed class LayoutMigrations(string projectFolder)
{
    internal IEnumerable<Migration> Rules()
    {
        LegacyRuleInputs? inputs = null;
        ValueList<string>? pages = null;
        ValueList<string>? calculations = null;

        var onFailure = UpgradeFinding.Manual("layouts.keptOnFailure");
        yield return Migration.Define("layouts.documents", PlanPages) with
        {
            FailureAction = onFailure,
        };
        foreach (var migration in AppMigrations.LayoutSettings(projectFolder))
            yield return migration;
        yield return Migration.Define("layouts.calculations", PlanCalculations) with
        {
            FailureAction = onFailure,
        };

        var retained = new Lazy<IReadOnlySet<string>>(() =>
            pages is { } pageSets && calculations is { } calculationSets
                ? pageSets.Concat(calculationSets).ToHashSet(StringComparer.Ordinal)
                : throw new InvalidOperationException("Layout cleanup requires both page and calculation decisions.")
        );
        yield return Migration.Define("layouts.cleanup", context => Cleanup(context, Inputs(context), retained.Value));
        yield return Migration.Define("layouts.tasks", context => MoveToTasks(context, retained.Value));

        LegacyRuleInputs Inputs(MigrationContext context) => inputs ??= new LegacyRuleInputs(context.Files);

        async Task<MigrationResult> PlanPages(MigrationContext context)
        {
            var conversion = await ConvertLayouts(context, Inputs(context));
            pages = conversion.RetainedSets;
            return conversion.Proposal;
        }

        MigrationResult PlanCalculations(MigrationContext context)
        {
            var conversion = DataProcessorMigration.Convert(context, Inputs(context));
            calculations = conversion.RetainedSets;
            return conversion.Proposal;
        }
    }

    private async Task<LayoutConversion> ConvertLayouts(MigrationContext context, LegacyRuleInputs inputs)
    {
        var workspace = await LayoutMigrationWorkspace.Load(projectFolder, context.CancellationToken);
        if (workspace is null)
            return new LayoutConversion(
                ReportLayouts([UpgradeFinding.Skip("layouts.noUi")], new OptionalIndicatorUpdates(0, [], []), []),
                []
            );

        OrganizationLookupLayoutMigration.Apply(workspace);
        CamelCaseLayoutPropertyMigration.Apply(workspace);
        DatepickerTimeStampMigrator.Apply(workspace);
        HeadingLayoutMigration.Apply(workspace);
        FileUploadWithTagLayoutMigration.Apply(workspace);
        var properties = ComponentFormPropertiesMigration.Apply(workspace);
        DatepickerFormatMigration.Apply(workspace);
        GridXlMigration.Apply(workspace);
        var saveDelay = SaveWhileTypingMigration.Apply(workspace);
        ShowBackButtonMigrator.Apply(workspace);
        InvalidValidationMaskMigration.Apply(workspace);
        var deprecated = DeprecatedLayoutPropertiesMigrator.Apply(workspace);
        var rules = new ConditionalRenderingConverter(workspace).ConvertAllLayoutSets(inputs);
        var indicators = OptionalIndicatorLayoutMigration.Apply(workspace);
        var edits = workspace.PlanEdits(context.CancellationToken);

        var pages = new List<UpgradeFinding>();
        if (edits.Count > 0)
            pages.Add(
                UpgradeFinding.Changed(
                    "layouts.updated",
                    evidence:
                    [
                        .. edits.Select(edit =>
                            UpgradeEvidence.File(UpgradeEvidence.Relative(projectFolder, edit.Path))
                        ),
                    ]
                )
            );
        if (rules.Counts.Count > 0)
            pages.Add(
                UpgradeFinding.Checked(
                    "layouts.conditionalRules",
                    new ConditionalRuleSummary([.. rules.Counts]),
                    evidence: [.. rules.Counts.Select(rule => UpgradeEvidence.File(rule.File))]
                )
            );
        pages.AddRange(properties.Report.Findings);
        if (saveDelay is not null)
            pages.Add(saveDelay);
        var retained = new HashSet<string>(rules.RetainedSets, StringComparer.Ordinal);
        foreach (var conflict in workspace.Conflicts)
        {
            retained.Add(LayoutSetNameFor(conflict.Subject));
            pages.Add(conflict);
        }
        if (deprecated.ManualActionRequired)
        {
            foreach (var issue in deprecated.Issues)
                retained.Add(LayoutSetNameFor(issue.Component.Path));
            pages.Add(deprecated.ManualReview());
        }

        pages.AddRange(rules.Findings);
        foreach (var file in workspace.ManualLayouts)
        {
            retained.Add(LayoutSetNameFor(file.FilePath));
            if (rules.ReportedPages.Contains(file.RelativePath))
                continue;

            var path = UpgradeEvidence.Relative(projectFolder, file.FilePath);
            pages.Add(UpgradeFinding.Manual("layouts.pending", subject: path, evidence: [UpgradeEvidence.File(path)]));
        }
        foreach (var issue in workspace.UnreadableFiles)
        {
            retained.Add(LayoutSetNameFor(issue.FilePath));
            pages.Add(UpgradeFinding.Manual("layouts.unreadable", issue.Failure, issue.Site.Path, [issue.Site]));
        }

        return new LayoutConversion(ReportLayouts(pages, indicators, edits), [.. retained]);
    }

    // Both checks work on the same syntax tree and produce one edit per layout.
    private MigrationResult ReportLayouts(
        IReadOnlyList<UpgradeFinding> pages,
        OptionalIndicatorUpdates indicators,
        IReadOnlyList<DocumentEdit> edits
    )
    {
        var markers = new List<UpgradeFinding>();
        if (indicators.Changes > 0)
            markers.Add(
                UpgradeFinding.Changed(
                    "layouts.markersRemoved",
                    new MarkersRemoved(indicators.Changes),
                    evidence:
                    [
                        .. indicators.UpdatedFiles.Select(path =>
                            UpgradeEvidence.File(path, symbol: "labelSettings.optionalIndicator")
                        ),
                    ]
                )
            );
        else
            markers.Add(UpgradeFinding.Skip("layouts.markersUnchanged"));
        foreach (var file in indicators.SkippedFiles)
        {
            var path = UpgradeEvidence.Relative(projectFolder, file);
            markers.Add(
                UpgradeFinding.Review("layouts.markerPending", subject: path, evidence: [UpgradeEvidence.File(path)])
            );
        }
        markers.Add(UpgradeFinding.Info("layouts.markerDefaults"));

        return MigrationResult.Grouped(
            [new UpgradePart("layouts.pages", pages), new UpgradePart("layouts.markers", markers)],
            edits
        );
    }

    private static string LayoutSetNameFor(string layoutFile) =>
        Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(layoutFile)))
        ?? throw new InvalidDataException($"Missing layout set for {layoutFile}.");

    private MigrationResult Cleanup(MigrationContext context, LegacyRuleInputs inputs, IReadOnlySet<string> retained)
    {
        var findings = new List<UpgradeFinding>();
        var removals = new List<DocumentEdit>();
        var kept = new List<LegacyRuleSet>();
        foreach (var set in inputs.Sets)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (retained.Contains(set.Name))
                kept.Add(set);
            else
                removals.AddRange(set.Retire());
        }
        if (removals.Count > 0)
        {
            var configurations = removals.Count(edit => Path.GetFileName(edit.Path) == LegacyRuleSet.ConfigurationName);
            findings.Add(
                UpgradeFinding.Changed(
                    "layouts.retiredRules",
                    new LegacyRulesRetired(configurations, removals.Count - configurations),
                    evidence:
                    [
                        .. removals.Select(edit =>
                            UpgradeEvidence.File(UpgradeEvidence.Relative(projectFolder, edit.Path))
                        ),
                    ]
                )
            );
        }
        if (kept.Count > 0)
            findings.Add(
                UpgradeFinding.Manual(
                    "layouts.keptRules",
                    new RetainedLayoutSets([.. kept.Select(set => set.Name)]),
                    evidence: [.. kept.Select(set => UpgradeEvidence.File(set.RelativeFolder))]
                )
            );
        return new MigrationResult(findings, removals);
    }

    private MigrationResult MoveToTasks(MigrationContext context, IReadOnlySet<string> retained)
    {
        var uiPath = AppFiles.UiDirectory(projectFolder);
        if (retained.Count > 0 && File.Exists(Path.Combine(uiPath, AppPaths.LayoutSetsFileName)))
        {
            return new MigrationResult([
                UpgradeFinding.Manual(
                    "layouts.keptFolders",
                    new RetainedLayoutSets([.. retained.Order(StringComparer.Ordinal)]),
                    evidence: [UpgradeEvidence.File(AppPaths.LayoutSets)]
                ),
            ]);
        }

        return new LayoutSetsToTaskUiMigrator(context.Files).Plan();
    }
}
