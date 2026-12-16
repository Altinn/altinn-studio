using System.Text.Json;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.Models;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingRules;

/// <summary>Converts legacy rules to hidden expressions on the shared layout documents.</summary>
internal sealed class ConditionalRenderingConverter(LayoutMigrationWorkspace workspace)
{
    private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    internal (
        IReadOnlyList<(string File, int Total, int Converted)> Counts,
        IReadOnlyList<UpgradeFinding> Findings,
        IReadOnlySet<string> RetainedSets
    ) ConvertAllLayoutSets(LegacyRuleInputs inputs)
    {
        var findings = new List<UpgradeFinding>();
        using var reader = RuleLayoutReader.ForConditions(inputs.Root, findings.Add);
        var retained = new HashSet<string>(StringComparer.Ordinal);
        var counts = new List<(string File, int Total, int Converted)>();
        foreach (var set in inputs.Sets)
        {
            if (set.Rules is null)
            {
                // The common rule check reports all unreadable configurations together.
                retained.Add(set.Name);
                continue;
            }
            if (set.Rules.ConditionalRendering is not { Count: > 0 } rules)
                continue;

            var firstFinding = findings.Count;
            try
            {
                var (converted, dropped) = ConvertLayoutSet(inputs, set, reader, rules, findings);
                // A rule v8 never applied is dropped, not counted as one left to convert.
                if (rules.Count > dropped)
                    counts.Add((set.Configuration.Path, rules.Count - dropped, converted));
            }
            catch (Exception exception)
            {
                findings.Add(
                    UpgradeFinding.Manual(
                        "layouts.conditionalFailed",
                        $"Layout set '{set.Name}': conditional rendering conversion failed: {exception.Message}",
                        [set.Configuration]
                    )
                );
            }

            if (findings.Skip(firstFinding).Any(finding => finding.RequiresManualWork))
                retained.Add(set.Name);
        }

        return (counts, findings, retained);
    }

    private (int Converted, int Dropped) ConvertLayoutSet(
        LegacyRuleInputs inputs,
        LegacyRuleSet set,
        RuleLayoutReader reader,
        Dictionary<string, ConditionalRenderingRule> rules,
        List<UpgradeFinding> findings
    )
    {
        if (set.Handler(findings.Add) is not { } handler)
            return Drop("layouts.conditionalHandler", $"has no {LegacyRuleSet.HandlerName}", set.HandlerFile);
        if (handler.LacksConditionalObject)
            return Drop(
                "layouts.conditionalHandler",
                $"has a {LegacyRuleSet.HandlerName} without conditionalRuleHandlerObject",
                set.HandlerFile
            );
        var layouts = Path.Combine(set.Folder, AppPaths.LayoutsFolderName);
        if (!Directory.Exists(layouts))
            return Drop(
                "layouts.conditionalDirectory",
                "has no layouts folder",
                UpgradeEvidence.File($"{set.RelativeFolder}/{AppPaths.LayoutsFolderName}")
            );
        var pages = workspace.ManualLayoutsIn(layouts).ToArray();
        if (pages.Length > 0)
        {
            var marked = PendingConditionalRules.Recover(rules, workspace, layouts, pages);
            UpgradeEvidence[] evidence = marked is null
                ? [set.Configuration]
                : [set.Configuration, .. marked.Select(path => UpgradeEvidence.File(path, symbol: "hidden"))];
            findings.Add(
                UpgradeFinding.Warning(
                    "layouts.conditionalPending",
                    $"Layout set '{set.Name}' still contains a MANUAL CONVERSION REQUIRED marker. "
                        + "Finish that expression before re-running rule conversion.",
                    evidence
                )
            );
            return (0, 0);
        }
        if (workspace.HasUnreadableFileIn(layouts))
        {
            findings.Add(
                UpgradeFinding.Warning(
                    "layouts.conditionalUnreadable",
                    $"Layout set '{set.Name}' has an unreadable layout file. Conditional rendering was not "
                        + "converted because its target components cannot be checked safely; legacy rules were kept.",
                    [set.Configuration]
                )
            );
            return (0, 0);
        }

        var injector = new ComponentHiddenExpressionInjector(new LayoutFileManager(workspace, layouts));
        var metadata = new ConditionalRuleInputMetadata(
            inputs,
            set.Name,
            reader,
            workspace.DocumentsIn(layouts).Select(page => page.OriginalText),
            findings.Add
        );
        var converter = new ExpressionConverter(handler.GetGlobalConstants(), handler.GetAllConditionalFunctions());
        var converted = 0;
        var dropped = 0;
        foreach (var (ruleId, rule) in rules)
        {
            var functionName = rule.SelectedFunction ?? "";
            var function = handler.GetConditionalFunction(functionName);
            if (function is null && handler.LacksConditionalFunction(functionName))
            {
                findings.Add(
                    UpgradeFinding.Warning(
                        "layouts.conditionalFunction",
                        $"Layout set '{set.Name}': dropped conditional rendering rule '{ruleId}' because "
                            + $"{LegacyRuleSet.HandlerName} does not define '{functionName}', so v8 never applied it.",
                        [set.Configuration, set.HandlerFile]
                    )
                );
                dropped++;
                continue;
            }
            var parameters = rule.InputParams ?? [];
            var result = function is null
                ? ConversionResult.Failed(
                    new ConditionalFailure.Expression(ConditionalExpressionIssue.FunctionMissing, functionName)
                )
                : converter.Convert(
                    function.Implementation,
                    parameters,
                    rule.SelectedAction ?? "Hide",
                    metadata.GetTypes(parameters),
                    metadata.GetOptions(parameters)
                );

            if (rule.SelectedFields is not { Count: > 0 } fields)
            {
                findings.Add(
                    UpgradeFinding.Warning(
                        "layouts.conditionalEmpty",
                        $"Layout set '{set.Name}': dropped conditional rendering rule '{ruleId}' because it has no "
                            + "target components, so v8 never applied it.",
                        [set.Configuration]
                    )
                );
                dropped++;
                continue;
            }

            // Only a failed conversion embeds the source rule in the generated layout.
            var original = result.Failure is null ? null : JsonSerializer.Serialize(rule, _jsonOptions);
            var unresolved = new List<InjectionResult>();
            foreach (var componentId in rule.ComponentIds())
            {
                var target = injector.InjectHiddenExpression(
                    componentId,
                    result,
                    ruleId,
                    function?.Implementation,
                    original
                );
                if (
                    target.Status
                    is InjectionStatus.ComponentNotFound
                        or InjectionStatus.ConversionFailed
                        or InjectionStatus.PendingConversion
                )
                    unresolved.Add(target);
            }

            // Preserve the count of translated rules even if only some targets could be found.
            if (result.Failure is null && unresolved.Count < fields.Count)
                converted++;
            else if (
                unresolved.Count == fields.Count
                && unresolved.All(target => target.Status == InjectionStatus.ComponentNotFound)
            )
                dropped++;

            foreach (var target in unresolved)
            {
                if (target.Status == InjectionStatus.ComponentNotFound)
                {
                    findings.Add(
                        UpgradeFinding.Warning(
                            "layouts.conditionalMissingTarget",
                            $"Layout set '{set.Name}': dropped component '{target.ComponentId}' from conditional "
                                + $"rendering rule '{ruleId}' because no layout has it, so v8 never applied the rule to it.",
                            [set.Configuration]
                        )
                    );
                    continue;
                }
                UpgradeEvidence[] evidence = target.LayoutFile is { } layoutFile
                    ? [set.Configuration, UpgradeEvidence.File(layoutFile, symbol: "hidden")]
                    : [set.Configuration];
                findings.Add(
                    UpgradeFinding.Manual(
                        "layouts.conditionalTargets",
                        ConditionalTargetText(set.Name, ruleId, target, result.Failure),
                        evidence
                    )
                );
            }
        }
        return (converted, dropped);

        (int Converted, int Dropped) Drop(string code, string reason, UpgradeEvidence missing)
        {
            var names = string.Join(", ", rules.Keys.Select(ruleId => $"'{ruleId}'"));
            findings.Add(
                UpgradeFinding.Warning(
                    code,
                    $"Layout set '{set.Name}' {reason}, so v8 never applied its conditional rendering rules. "
                        + $"Dropped {names}.",
                    [set.Configuration, missing]
                )
            );
            return (0, rules.Count);
        }
    }

    private static string ConditionalTargetText(
        string set,
        string ruleId,
        InjectionResult target,
        ConditionalFailure? failure
    )
    {
        var component = target.ComponentId;
        var reason =
            target.Status == InjectionStatus.PendingConversion
                ? $"Conversion still requires manual work for component '{component}'"
                : $"Conversion failed for component '{component}': {(failure ?? throw new InvalidDataException("Missing failure.")).Message}";
        return $"Layout set '{set}', rule '{ruleId}', component '{component}': {reason}. "
            + "Replace MANUAL_CONVERSION_REQUIRED in the named layout with a valid hidden expression, "
            + "then remove this rule from RuleConfiguration.json before rerunning.";
    }
}
