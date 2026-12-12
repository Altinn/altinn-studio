using System.Text.Json;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.Models;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingRules;

/// <summary>Converts legacy rules to hidden expressions on the shared layout documents.</summary>
internal sealed class ConditionalRenderingConverter(string projectFolder, LayoutMigrationWorkspace workspace)
{
    private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    internal ConditionalConversions ConvertAllLayoutSets(LegacyRuleInputs? inputs = null)
    {
        inputs ??= new LegacyRuleInputs(projectFolder);
        var findings = new List<UpgradeFinding>();
        var retained = new HashSet<string>(StringComparer.Ordinal);
        var counts = new List<ConditionalRuleCount>();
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
                var converted = ConvertLayoutSet(inputs, set, rules, findings);
                counts.Add(new ConditionalRuleCount(set.Configuration.Path, rules.Count, converted));
            }
            catch (Exception exception)
            {
                findings.Add(
                    UpgradeFinding.Manual(
                        "layouts.conditionalFailed",
                        FileFailure.From(exception),
                        set.Name,
                        [set.Configuration]
                    )
                );
            }

            if (findings.Skip(firstFinding).Any(finding => finding.RequiresManualWork))
                retained.Add(set.Name);
        }

        return new ConditionalConversions(counts, findings, retained);
    }

    private int ConvertLayoutSet(
        LegacyRuleInputs inputs,
        LegacyRuleSet set,
        Dictionary<string, ConditionalRenderingRule> rules,
        List<UpgradeFinding> findings
    )
    {
        if (set.Handler(findings.Add) is not { } handler)
            return Block("layouts.conditionalHandler", set.HandlerFile);
        var layouts = Path.Combine(set.Folder, AppPaths.LayoutsFolderName);
        if (!Directory.Exists(layouts))
            return Block(
                "layouts.conditionalDirectory",
                UpgradeEvidence.File($"{set.RelativeFolder}/{AppPaths.LayoutsFolderName}")
            );
        if (workspace.HasManualConversionFileIn(layouts))
            return Block("layouts.conditionalPending");
        if (workspace.HasUnreadableFileIn(layouts))
            return Block("layouts.conditionalUnreadable");

        var injector = new ComponentHiddenExpressionInjector(new LayoutFileManager(workspace, layouts));
        var metadata = new ConditionalRuleInputMetadata(projectFolder, set.Folder, findings.Add, inputs);
        var converter = new ExpressionConverter(handler.GetGlobalConstants(), handler.GetAllConditionalFunctions());
        var converted = 0;
        foreach (var (ruleId, rule) in rules)
        {
            var functionName = rule.SelectedFunction ?? "";
            var function = handler.GetConditionalFunction(functionName);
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
                    UpgradeFinding.Manual(
                        "layouts.conditionalEmpty",
                        new EmptyConditionalRule(ruleId),
                        set.Name,
                        [set.Configuration]
                    )
                );
                continue;
            }

            // Only a failed conversion embeds the source rule in the generated layout.
            var original = result.Failure is null ? null : JsonSerializer.Serialize(rule, _jsonOptions);
            var unresolved = new List<InjectionResult>();
            foreach (var field in fields.Values)
            {
                var target = injector.InjectHiddenExpression(
                    ComponentId(field),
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
            if (unresolved.Count == 0)
                continue;

            findings.Add(
                UpgradeFinding.Manual(
                    "layouts.conditionalTargets",
                    new ConditionalTargets(ruleId, [.. unresolved], result.Failure),
                    set.Name,
                    [
                        set.Configuration,
                        .. unresolved
                            .Select(target => target.LayoutFile)
                            .OfType<string>()
                            .Distinct(StringComparer.Ordinal)
                            .Select(path => UpgradeEvidence.File(path, symbol: "hidden")),
                    ]
                )
            );
        }
        return converted;

        int Block(string code, UpgradeEvidence? missing = null)
        {
            findings.Add(
                UpgradeFinding.Manual(
                    code,
                    subject: set.Name,
                    evidence: missing is null ? [set.Configuration] : [set.Configuration, missing]
                )
            );
            return 0;
        }
    }

    private static string ComponentId(string field) =>
        field.Replace("[{0}]", "").Replace("[{1}]", "").Replace("{0}", "").Replace("{1}", "");
}

internal sealed record ConditionalConversions(
    IReadOnlyList<ConditionalRuleCount> Counts,
    IReadOnlyList<UpgradeFinding> Findings,
    IReadOnlySet<string> RetainedSets
);

internal sealed record ConditionalRuleCount(string File, int Total, int Converted);

internal sealed record ConditionalRuleSummary(ValueList<ConditionalRuleCount> Counts) : UpgradeDetail;

internal sealed record EmptyConditionalRule(string RuleId) : UpgradeDetail;

internal sealed record ConditionalTargets(
    string RuleId,
    ValueList<InjectionResult> Targets,
    ConditionalFailure? Failure
) : UpgradeDetail;
