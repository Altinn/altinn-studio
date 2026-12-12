using Altinn.Studio.Cli.Upgrade.v8Tov9.DatepickerMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.DeprecatedLayoutPropertiesMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.LayoutSetsMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.NavigationButtonsMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingRules;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Conversions contribute to one retention set. A legacy input may be retired only when every
/// consumer has finished and no consumer still needs the layout set for manual work.
/// </summary>
internal sealed class LayoutMigrations(string projectFolder)
{
    private readonly LegacyRuleInputs _inputs = new(projectFolder);
    private readonly HashSet<string> layoutSetsToKeep = new(StringComparer.Ordinal);

    internal IEnumerable<Migration> Rules()
    {
        const string retained =
            "Kept all legacy rule files and layout-set folders because a migration failed. Resolve the reported error before rerunning.";
        yield return Migration.Define(
            "layouts.documents",
            "Layout files",
            "No v9 layout changes found",
            ConvertLayouts
        ) with
        {
            FailureGuidance = retained,
        };
        foreach (var migration in AppMigrations.LayoutSettings(projectFolder))
            yield return migration;
        yield return Migration.Define(
            "layouts.calculations",
            "Calculations and data processors",
            "No calculations to convert",
            context => DataProcessorMigration.Convert(context, _inputs, layoutSetsToKeep)
        ) with
        {
            FailureGuidance = retained,
        };
        yield return Migration.Define(
            "layouts.cleanup",
            "Legacy rule files",
            "No legacy rule files found to cleanup",
            Cleanup
        );
        yield return Migration.Define(
            "layouts.tasks",
            "Task-folder UI settings",
            "No layout-sets.json found",
            MoveToTasks
        );
    }

    private async ValueTask<MigrationResult> ConvertLayouts(MigrationContext context)
    {
        var workspace = await LayoutMigrationWorkspace.Load(projectFolder, context.CancellationToken);
        if (workspace is null)
            return ReportLayouts([UpgradeFinding.Skip("layouts.noUi")], new OptionalIndicatorUpdates(0, [], []), []);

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
        var rules = new ConditionalRenderingConverter(projectFolder, workspace).ConvertAllLayoutSets(_inputs);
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
        foreach (var conflict in workspace.Conflicts)
        {
            layoutSetsToKeep.Add(LayoutSetNameFor(conflict.Subject));
            pages.Add(conflict);
        }
        if (deprecated.ManualActionRequired)
        {
            foreach (var issue in deprecated.Issues)
                layoutSetsToKeep.Add(LayoutSetNameFor(issue.Component.Path));
            pages.Add(deprecated.ManualReview());
        }

        layoutSetsToKeep.UnionWith(rules.RetainedSets);
        pages.AddRange(rules.Findings);
        foreach (var file in workspace.ManualLayouts)
        {
            layoutSetsToKeep.Add(LayoutSetNameFor(file.FilePath));
            if (rules.ReportedPages.Contains(file.RelativePath))
                continue;

            var path = UpgradeEvidence.Relative(projectFolder, file.FilePath);
            pages.Add(UpgradeFinding.Manual("layouts.pending", subject: path, evidence: [UpgradeEvidence.File(path)]));
        }
        foreach (var issue in workspace.UnreadableFiles)
        {
            layoutSetsToKeep.Add(LayoutSetNameFor(issue.FilePath));
            pages.Add(UpgradeFinding.Manual("layouts.unreadable", issue.Failure, issue.Site.Path, [issue.Site]));
        }

        return ReportLayouts(pages, indicators, edits);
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
            [UpgradeStep.Part("layouts.pages", pages), UpgradeStep.Part("layouts.markers", markers)],
            edits
        );
    }

    private static string LayoutSetNameFor(string layoutFile) =>
        Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(layoutFile)))
        ?? throw new InvalidDataException($"Missing layout set for {layoutFile}.");

    private MigrationResult Cleanup(MigrationContext context)
    {
        var log = new MigrationLog();
        var removals = new List<DocumentEdit>();
        var kept = new List<LegacyRuleSet>();
        foreach (var set in _inputs.Sets)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (layoutSetsToKeep.Contains(set.Name))
                kept.Add(set);
            else
                removals.AddRange(set.Retire());
        }
        if (removals.Count > 0)
        {
            var configurations = removals.Count(edit => Path.GetFileName(edit.Path) == LegacyRuleSet.ConfigurationName);
            log.Add(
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
            log.Add(
                UpgradeFinding.Manual(
                    "layouts.keptRules",
                    new RetainedLayoutSets([.. kept.Select(set => set.Name)]),
                    evidence: [.. kept.Select(set => UpgradeEvidence.File(set.RelativeFolder))]
                )
            );
        return log.Result.WithEdits(removals);
    }

    private MigrationResult MoveToTasks(MigrationContext context)
    {
        var log = new MigrationLog();
        var uiPath = AppFiles.UiDirectory(projectFolder);
        if (layoutSetsToKeep.Count > 0 && File.Exists(Path.Combine(uiPath, AppPaths.LayoutSetsFileName)))
        {
            log.Add(
                UpgradeFinding.Manual(
                    "layouts.keptFolders",
                    new RetainedLayoutSets([.. layoutSetsToKeep.Order(StringComparer.Ordinal)]),
                    evidence: [UpgradeEvidence.File(AppPaths.LayoutSets)]
                )
            );
            return log.Result;
        }

        var result = new LayoutSetsToTaskUiMigrator(context.Files, context.Edits).Migrate();
        log.AddRange(result.Findings);
        if (result.LayoutSetsDeleted || result.Transfers.Count > 0)
        {
            var completed = result.LayoutSetsDeleted
                ? new LayoutFolderSummary(
                    result.MigratedFolderCount,
                    result.RenamedFolderCount,
                    result.CopiedFolderCount,
                    result.DeletedSourceFolderCount,
                    result.MigratedGlobalSettings
                )
                : null;
            log.Add(
                UpgradeFinding.Changed(
                    result.LayoutSetsDeleted ? "layouts.movedFolders" : "layouts.copiedPages",
                    new LayoutFolders(result.Transfers, completed),
                    evidence: [.. result.Edits.Select(edit => UpgradeEvidence.File($"{AppPaths.Ui}/{edit.Path}"))]
                )
            );
        }
        else if (result.Findings.Count == 0)
            log.Add(UpgradeFinding.Skip("layouts.noLayoutSets"));

        return log.Result;
    }
}
