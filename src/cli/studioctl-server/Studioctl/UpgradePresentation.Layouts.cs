using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.DeprecatedLayoutPropertiesMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingRules;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.DataProcessingRules;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    internal static bool HasPendingLayoutRules(IReadOnlyList<UpgradeFinding> findings) =>
        findings.Any(finding => finding.Detail is ConditionalTargets { FromMarkers: true });

    // The CLI used one reminder per set followed by one per file. Keep that presentation on
    // retry even though callers can now inspect each outstanding rule and component separately.
    internal static IEnumerable<UpgradeMessage> PendingLayoutMessages(
        IReadOnlyList<UpgradeFinding> findings,
        string? root
    )
    {
        var sets = findings
            .Where(finding => finding.Detail is ConditionalTargets { FromMarkers: true })
            .Select(finding => finding.Subject)
            .ToHashSet(StringComparer.Ordinal);
        var reported = new HashSet<string>(StringComparer.Ordinal);
        var pages = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var finding in findings)
        {
            if (sets.Contains(finding.Subject) && finding.Detail is ConditionalTargets or EmptyConditionalRule)
            {
                if (reported.Add(finding.Subject))
                    yield return new UpgradeMessage(PendingSetText(finding.Subject), Status(finding));
                if (finding.Detail is ConditionalTargets targets)
                    pages.UnionWith(targets.Pages);
                continue;
            }
            if (finding.Code == "layouts.pending")
            {
                pages.Add(finding.Subject);
                continue;
            }
            if (pages.Count > 0 && (finding.Code == "layouts.unreadable" || finding.PartId == "layouts.markers"))
            {
                foreach (var message in PendingPages())
                    yield return message;
                pages.Clear();
            }
            foreach (var message in Messages(finding, root))
                yield return message;
        }
        foreach (var message in PendingPages())
            yield return message;

        IEnumerable<UpgradeMessage> PendingPages() =>
            pages.Select(path => new UpgradeMessage(PendingPageText(root, path), UpgradeMessageStatus.Todo));
    }

    private static string PendingPageText(string? root, string path) =>
        $"{CheckoutFile(root, path)} still contains a MANUAL CONVERSION REQUIRED marker. Replace it with a valid hidden "
        + "expression and remove the corresponding rule from RuleConfiguration.json before rerunning.";

    private static string PendingSetText(string set) =>
        $"Layout set '{set}' still contains a MANUAL CONVERSION REQUIRED marker. "
        + "Finish that expression before re-running rule conversion.";

    private static IEnumerable<UpgradeMessage> LayoutMessages(UpgradeFinding finding, string? root)
    {
        if (finding is { Code: "layouts.requiredLabelsRemoved", Detail: RequiredLabelOverrides labels })
        {
            var file = Path.GetFileName(finding.Subject);
            foreach (var value in labels.Values)
                yield return new UpgradeMessage(
                    $"{file}: removed the override '{value}' of '{labels.Key}', so required fields show "
                        + "the default text in their tag.",
                    Status(finding)
                );
            yield break;
        }

        var status = Status(finding);
        switch (finding.Detail)
        {
            case DeprecatedProperties deprecated:
                foreach (var issue in deprecated.Issues)
                    yield return new UpgradeMessage(DeprecatedPropertyText(issue), UpgradeMessageStatus.Warning);
                yield return new UpgradeMessage(
                    "Some layout properties removed in v9 could not be converted automatically. Review the warnings above.",
                    status
                );
                break;
            case ConditionalTargets targets:
                foreach (var target in targets.Targets)
                    yield return new UpgradeMessage(ConditionalTargetText(finding.Subject, targets, target), status);
                break;
            case LegacyRulesRetired removed:
                yield return new UpgradeMessage(
                    $"Deleted {removed.Configurations} {LegacyRuleSet.ConfigurationName} files",
                    status
                );
                yield return new UpgradeMessage(
                    $"Deleted {removed.Handlers} {LegacyRuleSet.HandlerName} files",
                    status
                );
                break;
            case LayoutFolders { Completed: null }:
                // The legacy CLI reports the unresolved binding alone for a partial copy.
                break;
            case LayoutFolders { Completed: { } folders }:
                yield return new UpgradeMessage($"Migrated {folders.Migrated} UI folder(s)", status);
                yield return new UpgradeMessage(
                    $"Folder operations: {folders.Renamed} renamed, {folders.Copied} copied, {folders.DeletedSources} deleted source folder(s)",
                    status
                );
                if (folders.GlobalSettings)
                    yield return new UpgradeMessage($"Migrated global uiSettings to {AppPaths.UiSettings}", status);
                break;
            default:
                yield return new UpgradeMessage(LayoutDocumentText(finding, root), status);
                break;
        }
    }

    private static string LayoutDocumentText(UpgradeFinding finding, string? root)
    {
        var path = finding.Subject;
        return (finding.Code, finding.Detail) switch
        {
            ("layouts.noRequiredLabels", _) => $"No overrides of {path} found",
            ("layouts.textInvalid", LayoutJsonFailure failure) =>
                $"{Path.GetFileName(path)}: left untouched because it is not valid JSON ({failure.Diagnostic}).",
            ("layouts.textComments", _) =>
                $"{Path.GetFileName(path)}: left untouched because it has comments, which a rewrite would delete. Remove the "
                    + $"'{finding.Evidence[0].Symbol}' override by hand.",
            ("layouts.calculationJson", LayoutJsonFailure failure) =>
                $"Fix {AppPaths.ProjectRelative(path)} by hand: it is not valid JSON. {failure.Diagnostic}",
            ("layouts.calculationListProblems", CalculationListProblems problems) =>
                $"Convert calculations in {AppPaths.ProjectRelative(path)} to a list of {{ \"field\", \"expression\" }} items: "
                    + string.Join("; ", problems.Items.Select(CalculationListProblemText))
                    + ". Fix this and run the upgrade again, or convert the file by hand. "
                    + "v9 reads calculations only as that list.",
            ("layouts.calculationList", _) =>
                $"Converted calculations in {AppPaths.ProjectRelative(path)} to a list of field and expression",
            ("layouts.noUi", _) => "No UI directory found",
            ("layouts.updated", _) => $"Applied v9 layout changes across {finding.Evidence.Count} layout file(s)",
            ("layouts.saveWhileTyping", SaveDelay delay) => SaveWhileTypingWarning(delay),
            ("layouts.minimum", LayoutRequirement requirement) => RequirementText(requirement),
            ("layouts.bindingConflict", BindingConflict conflict) =>
                $"{CheckoutFile(root, path)}: {BindingConflictText(conflict)} Resolve the conflicting bindings before rerunning.",
            ("layouts.pending", _) => PendingPageText(root, path),
            ("layouts.unreadable", LayoutJsonFailure error) =>
                $"Skipped component conversion in {CheckoutFile(root, path)}. Fix the layout and rerun the upgrade. {error.Diagnostic}",
            ("layouts.markersRemoved", MarkersRemoved removed) =>
                $"Removed {removed.Count} redundant labelSettings.optionalIndicator setting(s) from {finding.Evidence.Count} layout file(s)",
            ("layouts.markersUnchanged", _) => "No redundant labelSettings.optionalIndicator settings found",
            ("layouts.markerPending", _) => $"{Path.GetFileName(path)}: left untouched pending manual rule conversion.",
            ("layouts.markerDefaults", _) =>
                "Following Designsystemet, required fields are now marked with a 'Må fylles ut' tag instead of '*', "
                    + "and fields that are not required are marked 'Valgfritt' by default. Set "
                    + "labelSettings.optionalIndicator to false on a component to hide the optional marker, and "
                    + "\"requiredIndicatorStyle\": \"asterisk\" in App/ui/Settings.json to mark required fields with '*'.",
            ("layouts.keptOnFailure", _) =>
                "Kept all legacy rule files and layout-set folders because a migration failed. Resolve the reported error before rerunning.",
            ("layouts.keptRules", RetainedLayoutSets kept) =>
                $"Kept legacy rule files in {kept.Names.Count} layout set(s) that still need manual work.",
            ("layouts.keptFolders", RetainedLayoutSets kept) =>
                "Kept layout-sets.json and its folders because layouts or legacy rules still need manual work in: "
                    + string.Join(", ", kept.Names)
                    + ". Resolve the reported TODOs before rerunning the upgrade.",
            ("layouts.noLayoutSets", _) => "No layout-sets.json found, skipping migration",
            ("layouts.handlerInvalid", FileFailure error) =>
                $"Failed to parse {CheckoutFile(root, path)}: {error.Diagnostic}",
            ("layouts.modelLoad", FileFailure error) =>
                $"Failed to load data model type from source: {error.Diagnostic}",
            ("layouts.modelDirectory", _) => $"Models directory not found: {CheckoutFile(root, path)}",
            ("layouts.modelSource", MissingModelSource source) =>
                $"Could not find model source file for class '{source.ClassName}'",
            ("layouts.optionsRead", InvalidOptionsJson problem) =>
                $"Could not read optional options file '{CheckoutFile(root, path)}': {problem.Error}",
            ("layouts.optionsRead", FileFailure error) =>
                $"Could not read optional options file '{CheckoutFile(root, path)}': {error.Diagnostic}",
            _ when finding.Code == "v9.rules.unreadable"
                    || finding.Code.StartsWith("layouts.processor", StringComparison.Ordinal)
                    || finding.Code.StartsWith("layouts.expression", StringComparison.Ordinal) => CalculationText(
                finding
            ),
            _ when finding.Code.StartsWith("layouts.conditional", StringComparison.Ordinal) => ConditionalText(finding),
            _ when finding.Code.StartsWith("layouts.navigation", StringComparison.Ordinal) => NavigationText(finding),
            _ => throw new InvalidDataException($"Missing layout presentation for {finding.Code}."),
        };
    }

    private static string CalculationListProblemText(CalculationListProblem problem) =>
        problem.Issue switch
        {
            CalculationListIssue.NotObject => "the file is not a JSON object",
            CalculationListIssue.NullCalculations => "\"calculations\" is null, not an object keyed by field or a list",
            CalculationListIssue.InvalidType => "\"calculations\" is neither an object keyed by field nor a list",
            CalculationListIssue.DuplicateCalculations => "\"calculations\" appears more than once",
            CalculationListIssue.InvalidCalculation => $"the calculation for \"{problem.Field}\" is not an object",
            CalculationListIssue.EmptyFieldName => $"the calculation for \"{problem.Field}\" has an empty field name",
            CalculationListIssue.MissingExpression => $"the calculation for \"{problem.Field}\" has no \"expression\"",
            CalculationListIssue.ConflictingField =>
                $"the calculation for \"{problem.Field}\" has a \"field\" property, which v9 reads as its field",
            _ => throw new ArgumentOutOfRangeException(nameof(problem)),
        };

    private static string ConditionalText(UpgradeFinding finding)
    {
        var set = finding.Subject;
        return (finding.Code, finding.Detail) switch
        {
            ("layouts.conditionalRules", ConditionalRuleSummary summary) =>
                $"Converted {summary.Counts.Sum(count => count.Converted)} of {summary.Counts.Sum(count => count.Total)} conditional rendering rule(s)",
            ("layouts.conditionalFailed", FileFailure failure) =>
                $"Layout set '{set}': conditional rendering conversion failed: {failure.Diagnostic}",
            ("layouts.conditionalHandler", _) =>
                $"Layout set '{set}': RuleHandler.js was not found, so conditional rendering rules "
                    + "could not be converted. Restore the handler or migrate the rules manually.",
            ("layouts.conditionalDirectory", _) =>
                $"Layout set '{set}': layouts directory not found; legacy rules were kept.",
            ("layouts.conditionalPending", _) => PendingSetText(set),
            ("layouts.conditionalUnreadable", _) =>
                $"Layout set '{set}' has an unreadable layout file. Conditional rendering was not "
                    + "converted because its target components cannot be checked safely; legacy rules were kept.",
            ("layouts.conditionalEmpty", EmptyConditionalRule rule) =>
                $"Layout set '{set}', rule '{rule.RuleId}' has no target components. "
                    + "Review and remove or migrate the rule manually.",
            _ => throw new InvalidDataException($"Missing conditional presentation for {finding.Code}."),
        };
    }

    private static string ConditionalTargetText(string set, ConditionalTargets rule, InjectionResult target)
    {
        var component = target.ComponentId;
        if (target.Status == InjectionStatus.ComponentNotFound)
            return $"Layout set '{set}', rule '{rule.RuleId}': component '{component}' was not found. Migrate this rule manually.";
        var reason =
            target.Status == InjectionStatus.PendingConversion
                ? $"Conversion still requires manual work for component '{component}'"
                : $"Conversion failed for component '{component}': {ConditionalFailureText(rule.Failure ?? throw new InvalidDataException("Missing failure."))}";
        return $"Layout set '{set}', rule '{rule.RuleId}', component '{component}': {reason}. "
            + "Replace MANUAL_CONVERSION_REQUIRED in the named layout with a valid hidden expression, "
            + "then remove this rule from RuleConfiguration.json before rerunning.";
    }

    private static string BindingConflictText(BindingConflict conflict) =>
        conflict.ComponentType is { } type
            ? $"Cannot rename {conflict.OldName} to {conflict.NewName}: both properties exist on {type}"
            : $"Cannot rename '{conflict.OldName}' to '{conflict.NewName}' because both properties exist. The component was left unchanged.";

    private static string DeprecatedPropertyText(DeprecatedProperty issue)
    {
        var component = issue.Component;
        var subject = $"{Path.GetFileName(component.Path)}: {component.Type} '{component.Id ?? "<no id>"}'";
        return issue switch
        {
            DeprecatedProperty.NonTextName invalid =>
                $"{subject} maps '{invalid.Field}' to a non-text query parameter name. "
                    + $"Convert this entry to `{issue.Property}` by hand.",
            DeprecatedProperty.DuplicateParameter duplicate =>
                $"{subject} already has a `{issue.Property}` entry named '{duplicate.Parameter}', "
                    + $"so the `mapping` entry for '{duplicate.Field}' was left in place. Decide which one to keep.",
            DeprecatedProperty.MissingBinding missing =>
                $"{subject} shows '{missing.Field}' in the summary, but no key in `dataModelBindings` "
                    + "points at that field. Set `summaryBinding` to the key you want to show and remove "
                    + "`bindingToShowInSummary`.",
            _ => throw new ArgumentOutOfRangeException(nameof(issue)),
        };
    }

    private static string RequirementText(LayoutRequirement requirement)
    {
        var (component, conflict) = requirement;
        var path = component.Path[(AppPaths.Ui.Length + 1)..];
        var reason = conflict switch
        {
            RequirementConflict.Expression =>
                $"uses an expression for `required`. Check whether `{conflict.Property}` enforces the same condition.",
            RequirementConflict.UnresolvedSubform =>
                $"could not resolve `minCount` through `layoutSet`, {AppPaths.TaskSettingsFileName} and {AppPaths.ProjectRelative(AppPaths.Metadata)}.",
            RequirementConflict.InvalidMinimum =>
                $"has a `{conflict.Property}` value that cannot be compared to `required` automatically.",
            RequirementConflict.Mismatch mismatch =>
                $"has conflicting requiredness. `required` is {mismatch.Required.ToString().ToLowerInvariant()} but {MinimumSource(mismatch)} is {mismatch.Minimum}.",
            _ => throw new ArgumentOutOfRangeException(nameof(requirement)),
        };
        return $"{path}: {component.Type} '{component.Id ?? "<missing id>"}' {reason} "
            + "Kept `required` for review. Set the intended minimum, then remove `required`.";
    }

    private static string MinimumSource(RequirementConflict.Mismatch mismatch)
    {
        if (mismatch.DataType is { } dataType)
            return $"`{mismatch.Property}` for data type '{dataType}' in {AppPaths.ProjectRelative(AppPaths.Metadata)}";
        return mismatch.Defaulted ? $"the default `{mismatch.Property}`" : $"`{mismatch.Property}`";
    }

    private static string SaveWhileTypingWarning(SaveDelay delay)
    {
        // Only the file name stays the same through the subsequent task-folder moves.
        var locations = delay
            .Components.GroupBy(component => component.Path, StringComparer.Ordinal)
            .Select(file =>
                $"{Path.GetFileName(file.Key)} ({string.Join(", ", file.Select(component => $"{component.Type} '{component.Id ?? "<unknown>"}'"))})"
            );
        return $"`saveWhileTyping` was set to `false` on {delay.Components.Count} component(s): "
            + $"{string.Join(", ", locations)}. Boolean values are no longer supported, so they were set to "
            + $"{delay.Milliseconds} milliseconds to wait considerably longer before saving while the "
            + "user types than the default of 400 milliseconds. To further reduce the number of automatic saves, "
            + "set `autoSaveBehavior` to `onChangePage`, either for all tasks in App/ui/Settings.json or for one "
            + "task under `pages` in App/ui/<task>/Settings.json.";
    }
}
