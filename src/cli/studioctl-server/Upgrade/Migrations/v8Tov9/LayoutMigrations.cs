using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.DatepickerMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.DeprecatedLayoutPropertiesMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.LayoutSetsMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.NavigationButtonsMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingRules;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>Each conversion decides which legacy sources it still needs. Cleanup requires both decisions.</summary>
internal sealed class LayoutMigrations(string projectFolder, CSharpSourceScanner? scanner = null)
{
    internal IEnumerable<Migration> Rules()
    {
        LegacyRuleInputs? inputs = null;
        ValueList<string>? pages = null;
        ValueList<string>? calculations = null;

        var onFailure = UpgradeFinding.Manual(
            "layouts.keptOnFailure",
            "Kept all legacy rule files and layout-set folders because a migration failed. Resolve the reported error before rerunning."
        );
        yield return Migration.Define("layouts.documents", "Layout files", PlanPages, "No v9 layout changes found") with
        {
            FailureAction = onFailure,
        };
        foreach (var migration in AppMigrations.LayoutSettings(projectFolder))
            yield return migration;
        yield return Migration.Define(
            "layouts.calculations",
            "Calculations and data processors",
            PlanCalculations,
            "No calculations to convert"
        ) with
        {
            FailureAction = onFailure,
        };

        IReadOnlySet<string> Retained()
        {
            if (pages is null || calculations is null)
                throw new InvalidOperationException(
                    "Layout retirement requires both layout and calculation decisions."
                );
            return pages.Value.Concat(calculations.Value).ToHashSet(StringComparer.Ordinal);
        }
        yield return Migration.Define(
            "layouts.cleanup",
            "Legacy rule files",
            context => Cleanup(context, Inputs(context), Retained()),
            "No legacy rule files found to cleanup"
        );
        yield return Migration.Define(
            "layouts.tasks",
            "Task-folder UI settings",
            context => MoveToTasks(context, Retained()),
            "No layout-sets.json found"
        );
        // After the folder moves, so that the paths it reports are the ones the app ends up with.
        yield return Migration.Define(
            "layouts.removedComponents",
            "Removed components",
            async context => new MigrationResult(
                await LayoutMigrationWorkspace.Load(projectFolder, context.CancellationToken) is { } workspace
                    ? RemovedComponentDetector.Detect(workspace)
                    : []
            ),
            "No removed components found"
        );

        LegacyRuleInputs Inputs(MigrationContext context) => inputs ??= new LegacyRuleInputs(context.App);

        async Task<MigrationResult> PlanPages(MigrationContext context)
        {
            var (proposal, retainedSets) = await ConvertLayouts(context, Inputs(context));
            pages = retainedSets;
            return proposal;
        }

        MigrationResult PlanCalculations(MigrationContext context)
        {
            var (proposal, retainedSets) = DataProcessorMigration.Convert(context, Inputs(context), scanner);
            calculations = retainedSets;
            return proposal;
        }
    }

    private async Task<(MigrationResult Proposal, ValueList<string> RetainedSets)> ConvertLayouts(
        MigrationContext context,
        LegacyRuleInputs inputs
    )
    {
        var workspace = await LayoutMigrationWorkspace.Load(projectFolder, context.CancellationToken);
        if (workspace is null)
            return (
                ReportLayouts(
                    [UpgradeFinding.Skip("layouts.noUi", "No UI directory found")],
                    new OptionalIndicatorUpdates(0, [], []),
                    []
                ),
                []
            );

        // First, so that every other step reads a property set to null as left out, as v8 did.
        NullLayoutPropertyMigration.Apply(workspace);
        OrganizationLookupLayoutMigration.Apply(workspace);
        CamelCaseLayoutPropertyMigration.Apply(workspace);
        DatepickerTimeStampMigrator.Apply(workspace);
        HeadingLayoutMigration.Apply(workspace);
        FileUploadWithTagLayoutMigration.Apply(workspace);
        var properties = ComponentFormPropertiesMigration.Apply(workspace);
        var optionSources = OptionSourceMigration.Apply(workspace);
        var unreadProperties = UnreadLayoutPropertiesMigration.Apply(workspace);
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
                    $"Applied v9 layout changes across {edits.Count} layout file(s)",
                    [.. edits.Select(edit => UpgradeEvidence.File(UpgradeEvidence.Relative(projectFolder, edit.Path)))]
                )
            );
        if (rules.Counts.Count > 0)
            pages.Add(
                UpgradeFinding.Checked(
                    "layouts.conditionalRules",
                    $"Converted {rules.Counts.Sum(count => count.Converted)} of {rules.Counts.Sum(count => count.Total)} conditional rendering rule(s)",
                    [.. rules.Counts.Select(rule => UpgradeEvidence.File(rule.File))]
                )
            );
        pages.AddRange(properties.Report.Findings);
        pages.AddRange(optionSources.Report.Findings);
        pages.AddRange(unreadProperties.Report.Findings);
        if (saveDelay is not null)
            pages.Add(saveDelay);
        var retained = new HashSet<string>(rules.RetainedSets, StringComparer.Ordinal);
        foreach (var conflict in workspace.Conflicts)
        {
            retained.Add(LayoutSetNameFor(conflict.Evidence[0].Path));
            pages.Add(conflict);
        }
        if (deprecated.ManualActionRequired)
        {
            foreach (var issue in deprecated.Issues)
                retained.Add(LayoutSetNameFor(issue.Evidence[0].Path));
            pages.AddRange(deprecated.ManualReview());
        }

        pages.AddRange(rules.Findings);
        foreach (var file in workspace.ManualLayouts.OrderBy(file => file.RelativePath, StringComparer.Ordinal))
        {
            retained.Add(LayoutSetNameFor(file.FilePath));
            var path = UpgradeEvidence.Relative(projectFolder, file.FilePath);
            pages.Add(
                UpgradeFinding.Manual(
                    "layouts.pending",
                    $"{LocalPath(path)} still contains a MANUAL CONVERSION REQUIRED marker. Replace it with a valid hidden "
                        + "expression and remove the corresponding rule from RuleConfiguration.json before rerunning.",
                    [UpgradeEvidence.File(path)]
                )
            );
        }
        foreach (var issue in workspace.UnreadableFiles)
        {
            retained.Add(LayoutSetNameFor(issue.FilePath));
            var path = UpgradeEvidence.Relative(projectFolder, issue.FilePath);
            pages.Add(
                UpgradeFinding.Manual(
                    "layouts.unreadable",
                    $"Skipped component conversion in {LocalPath(path)}. Fix the layout and rerun the upgrade. {issue.Diagnostic}",
                    [issue.Site]
                )
            );
        }

        return (ReportLayouts(pages, indicators, edits), [.. retained]);
    }

    private string LocalPath(string relativePath) =>
        Path.Join(projectFolder, relativePath.Replace('/', Path.DirectorySeparatorChar));

    // Both checks work on the same syntax tree and produce one edit per layout.
    private MigrationResult ReportLayouts(
        IReadOnlyList<UpgradeFinding> pages,
        OptionalIndicatorUpdates indicators,
        IReadOnlyList<WorkspaceEdit> edits
    )
    {
        var markers = new List<UpgradeFinding>();
        if (indicators.Changes > 0)
            markers.Add(
                UpgradeFinding.Changed(
                    "layouts.markersRemoved",
                    $"Removed {indicators.Changes} redundant labelSettings.optionalIndicator setting(s) from {indicators.UpdatedFiles.Count} layout file(s)",
                    [
                        .. indicators.UpdatedFiles.Select(path =>
                            UpgradeEvidence.File(path, symbol: "labelSettings.optionalIndicator")
                        ),
                    ]
                )
            );
        else
            markers.Add(
                UpgradeFinding.Skip(
                    "layouts.markersUnchanged",
                    "No redundant labelSettings.optionalIndicator settings found"
                )
            );
        foreach (var file in indicators.SkippedFiles)
        {
            var path = UpgradeEvidence.Relative(projectFolder, file);
            markers.Add(
                UpgradeFinding.Warning(
                    "layouts.markerPending",
                    $"{Path.GetFileName(path)}: left untouched pending manual rule conversion.",
                    [UpgradeEvidence.File(path)]
                )
            );
        }
        markers.Add(
            UpgradeFinding.Info(
                "layouts.markerDefaults",
                "Following Designsystemet, required fields are now marked with a 'Må fylles ut' tag instead of '*', "
                    + "and fields that are not required are marked 'Valgfritt' by default. Set "
                    + "labelSettings.optionalIndicator to false on a component to hide the optional marker, and "
                    + "\"requiredIndicatorStyle\": \"asterisk\" in App/ui/Settings.json to mark required fields with '*'."
            )
        );

        var all = new List<UpgradeFinding>(pages.Count == 0 ? 1 + markers.Count : pages.Count + markers.Count);
        if (pages.Count == 0)
            all.Add(UpgradeFinding.Skip("layouts.unchanged", "No v9 layout changes found"));
        else
            all.AddRange(pages);
        all.AddRange(markers);
        return new MigrationResult(all, edits);
    }

    private static string LayoutSetNameFor(string layoutFile) =>
        Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(layoutFile)))
        ?? throw new InvalidDataException($"Missing layout set for {layoutFile}.");

    private MigrationResult Cleanup(MigrationContext context, LegacyRuleInputs inputs, IReadOnlySet<string> retained)
    {
        var findings = new List<UpgradeFinding>();
        var removals = new List<WorkspaceEdit>();
        var kept = new List<LegacyRuleSet>();
        foreach (var set in inputs.Sets)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (retained.Contains(set.Name))
                kept.Add(set);
            else
                removals.AddRange(set.DeleteFiles());
        }
        if (removals.Count > 0)
        {
            var configurations = removals
                .Where(edit => Path.GetFileName(edit.Path) == LegacyRuleSet.ConfigurationName)
                .ToArray();
            var handlers = removals
                .Where(edit => Path.GetFileName(edit.Path) != LegacyRuleSet.ConfigurationName)
                .ToArray();
            if (configurations.Length > 0)
                findings.Add(
                    UpgradeFinding.Changed(
                        "layouts.retiredRules",
                        $"Deleted {configurations.Length} {LegacyRuleSet.ConfigurationName} files",
                        [
                            .. configurations.Select(edit =>
                                UpgradeEvidence.File(UpgradeEvidence.Relative(projectFolder, edit.Path))
                            ),
                        ]
                    )
                );
            if (handlers.Length > 0)
                findings.Add(
                    UpgradeFinding.Changed(
                        "layouts.retiredRules",
                        $"Deleted {handlers.Length} {LegacyRuleSet.HandlerName} files",
                        [
                            .. handlers.Select(edit =>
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
                    $"Kept legacy rule files in {kept.Count} layout set(s) that still need manual work.",
                    [.. kept.Select(set => UpgradeEvidence.File(set.RelativeFolder))]
                )
            );
        return new MigrationResult(findings, removals);
    }

    private MigrationResult MoveToTasks(MigrationContext context, IReadOnlySet<string> retained)
    {
        var uiPath = UpgradeApp.UiDirectory(projectFolder);
        if (retained.Count > 0 && File.Exists(Path.Combine(uiPath, AppPaths.LayoutSetsFileName)))
        {
            return new MigrationResult([
                UpgradeFinding.Manual(
                    "layouts.keptFolders",
                    "Kept layout-sets.json and its folders because layouts or legacy rules still need manual work in: "
                        + string.Join(", ", retained.Order(StringComparer.Ordinal))
                        + ". Resolve the reported TODOs before rerunning the upgrade.",
                    [UpgradeEvidence.File(AppPaths.LayoutSets)]
                ),
            ]);
        }

        return new LayoutSetsToTaskUiMigrator(context.App).Plan();
    }
}
