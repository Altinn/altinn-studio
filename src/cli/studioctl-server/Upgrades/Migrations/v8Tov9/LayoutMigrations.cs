using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.DatepickerMigration;
using Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.DeprecatedLayoutPropertiesMigration;
using Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.LayoutSetsMigration;
using Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.NavigationButtonsMigration;
using Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.RuleConfiguration;
using Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.RuleConfiguration.ConditionalRenderingRules;

namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9;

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
        var log = new MigrationLog();
        var workspace = await LayoutMigrationWorkspace.Load(projectFolder, context.CancellationToken);
        if (workspace is null)
        {
            log.Skip("No UI directory found");
            return ReportLayouts(log.Result, new LayoutMutationResult(0, 0));
        }

        OrganizationLookupLayoutMigration.Apply(workspace);
        CamelCaseLayoutPropertyMigration.Apply(workspace);
        DatepickerTimeStampMigrator.Apply(workspace);
        HeadingLayoutMigration.Apply(workspace);
        FileUploadWithTagLayoutMigration.Apply(workspace);
        var formPropertiesResult = ComponentFormPropertiesMigration.Apply(workspace);
        DatepickerFormatMigration.Apply(workspace);
        GridXlMigration.Apply(workspace);
        var saveWhileTypingWarning = SaveWhileTypingMigration.Apply(workspace);
        ShowBackButtonMigrator.Apply(workspace);
        InvalidValidationMaskMigration.Apply(workspace);
        var messages = new List<UpgradeMessage>();
        messages.AddRange(formPropertiesResult.Messages.Messages);
        if (saveWhileTypingWarning is not null)
            messages.Warn(saveWhileTypingWarning);
        foreach (var issue in workspace.Conflicts)
            messages.Todo($"{issue.FilePath}: {issue.Reason} Resolve the conflicting bindings before rerunning.");
        var deprecatedResult = new DeprecatedLayoutPropertiesMigrator().Apply(workspace);
        messages.WarnRange(deprecatedResult.Warnings);
        if (deprecatedResult.ManualActionRequired)
        {
            messages.Todo(
                "Some layout properties removed in v9 could not be converted automatically. Review the warnings above."
            );
        }

        var converter = new ConditionalRenderingConverter(projectFolder, workspace);
        var stats = converter.ConvertAllLayoutSets(_inputs);
        messages.AddRange(converter.MigrationResult.Messages);

        layoutSetsToKeep.UnionWith(converter.LayoutSetsRequiringManualWork);
        foreach (var issue in workspace.Conflicts)
            layoutSetsToKeep.Add(LayoutSetNameFor(issue.FilePath));
        foreach (var path in deprecatedResult.FilesRequiringManualWork)
            layoutSetsToKeep.Add(LayoutSetNameFor(path));
        foreach (var path in workspace.ManualConversionFiles)
        {
            layoutSetsToKeep.Add(LayoutSetNameFor(path));
            messages.Todo(
                $"{path} still contains a MANUAL CONVERSION REQUIRED marker. Replace it with a valid hidden "
                    + "expression and remove the corresponding rule from RuleConfiguration.json before rerunning."
            );
        }

        foreach (var issue in workspace.UnreadableFiles)
        {
            layoutSetsToKeep.Add(LayoutSetNameFor(issue.FilePath));
            messages.Todo($"{issue.FilePath} was left untouched: {issue.Reason}");
        }

        var indicators = OptionalIndicatorLayoutMigration.Apply(workspace);
        var edits = workspace.PlanEdits(context.CancellationToken);
        var changedFiles = edits.Count;
        if (changedFiles > 0)
        {
            log.Ok($"Applied v9 layout changes across {changedFiles} layout file(s)");
        }
        if (stats.TotalRules > 0)
            log.Ok($"Converted {stats.SuccessfulConversions} of {stats.TotalRules} conditional rendering rule(s)");

        foreach (var message in messages)
            log.Message(message.Status, message.Text);

        if (changedFiles == 0 && stats.TotalRules == 0 && messages.Count == 0)
            log.Skip("No v9 layout changes found");

        return ReportLayouts(log.Result.WithEdits(edits), indicators);
    }

    // Both checks work on the same syntax tree and produce one edit per layout. The public
    // command still reports the optional indicator check separately.
    private static MigrationResult ReportLayouts(MigrationResult layouts, LayoutMutationResult indicators)
    {
        var markers = new MigrationLog();
        if (indicators.Changes > 0)
            markers.Ok(
                $"Removed {indicators.Changes} redundant labelSettings.optionalIndicator setting(s) from {indicators.FilesChanged} layout file(s)"
            );
        else
            markers.Skip("No redundant labelSettings.optionalIndicator settings found");
        foreach (var path in indicators.SkippedFiles)
            markers.Warning($"{Path.GetFileName(path)}: left untouched pending manual rule conversion.");
        markers.Info(
            "Following Designsystemet, required fields are now marked with a 'Må fylles ut' tag instead of '*', "
                + "and fields that are not required are marked 'Valgfritt' by default. Set "
                + "labelSettings.optionalIndicator to false on a component to hide the optional marker, and "
                + "\"requiredIndicatorStyle\": \"asterisk\" in App/ui/Settings.json to mark required fields with '*'."
        );

        var markerMessages = markers.Result.Messages;
        return new MigrationResult([.. layouts.Messages, .. markerMessages], layouts.Findings, layouts.Edits)
        {
            Parts =
            [
                new UpgradeStep("Layout files", layouts.Messages),
                new UpgradeStep("Required and optional field markers", markerMessages),
            ],
        };
    }

    private static string LayoutSetNameFor(string layoutFile)
    {
        var layoutsDirectory = Path.GetDirectoryName(layoutFile);
        return layoutsDirectory is null ? "<unknown>" : Directory.GetParent(layoutsDirectory)?.Name ?? "<unknown>";
    }

    private MigrationResult Cleanup(MigrationContext context)
    {
        var log = new MigrationLog();
        var removals = new List<DocumentEdit>();
        var kept = 0;
        foreach (var set in _inputs.Sets)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (layoutSetsToKeep.Contains(set.Name))
                kept++;
            else
                removals.AddRange(set.Retire());
        }
        if (removals.Count > 0)
        {
            var configurations = removals.Count(edit => Path.GetFileName(edit.Path) == LegacyRuleSet.ConfigurationName);
            log.Ok($"Deleted {configurations} {LegacyRuleSet.ConfigurationName} files");
            log.Ok($"Deleted {removals.Count - configurations} {LegacyRuleSet.HandlerName} files");
        }
        if (kept > 0)
            log.Todo($"Kept legacy rule files in {kept} layout set(s) that still need manual work.");
        return log.Result.WithEdits(removals);
    }

    private MigrationResult MoveToTasks(MigrationContext context)
    {
        var log = new MigrationLog();
        var uiPath = AppFiles.UiDirectory(projectFolder);
        if (layoutSetsToKeep.Count > 0 && File.Exists(Path.Combine(uiPath, AppPaths.LayoutSetsFileName)))
        {
            log.Todo(
                "Kept layout-sets.json and its folders because layouts or legacy rules still need manual work in: "
                    + string.Join(", ", layoutSetsToKeep.Order(StringComparer.Ordinal))
                    + ". Resolve the reported TODOs before rerunning the upgrade."
            );
            return log.Result;
        }

        var migrator = new LayoutSetsToTaskUiMigrator(context.Files, context.Edits);
        var result = migrator.Migrate();

        if (result.Findings.Count > 0)
            log.DescribeStep(result.Findings);

        if (!result.LayoutSetsDeleted)
        {
            if (result.Findings.Count > 0)
                return log.Result;

            log.Skip("No layout-sets.json found, skipping migration");
            return log.Result;
        }

        log.Ok($"Migrated {result.MigratedFolderCount} UI folder(s)");
        log.Ok(
            $"Folder operations: {result.RenamedFolderCount} renamed, {result.CopiedFolderCount} copied, {result.DeletedSourceFolderCount} deleted source folder(s)"
        );
        if (result.MigratedGlobalSettings)
        {
            log.Ok("Migrated global uiSettings to App/ui/Settings.json");
        }

        return log.Result;
    }
}
