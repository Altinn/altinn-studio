using System.Text.Json;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.Models;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingRules;

/// <summary>Converts legacy rules to hidden expressions on the shared layout documents.</summary>
internal sealed class ConditionalRenderingConverter(LayoutMigrationWorkspace workspace)
{
    private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    internal ConditionalConversions ConvertAllLayoutSets(LegacyRuleInputs inputs)
    {
        var findings = new List<UpgradeFinding>();
        using var reader = RuleLayoutReader.ForConditions(inputs.Root, findings.Add);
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
                var converted = ConvertLayoutSet(inputs, set, reader, rules, findings);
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
        RuleLayoutReader reader,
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
        var pages = workspace.ManualLayoutsIn(layouts).ToArray();
        if (pages.Length > 0)
        {
            var pending = PendingConditionalRules.Recover(set, rules, workspace, layouts, pages);
            if (pending is null)
                return Block("layouts.conditionalPending");

            findings.AddRange(pending);
            return 0;
        }
        if (workspace.HasUnreadableFileIn(layouts))
            return Block("layouts.conditionalUnreadable");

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
                findings.Add(new EmptyConditionalRule(ruleId).Finding(set));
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
            if (unresolved.Count == 0)
                continue;

            findings.Add(new ConditionalTargets(ruleId, [.. unresolved], result.Failure).Finding(set));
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
}

internal sealed record ConditionalConversions(
    IReadOnlyList<ConditionalRuleCount> Counts,
    IReadOnlyList<UpgradeFinding> Findings,
    IReadOnlySet<string> RetainedSets
)
{
    internal IReadOnlySet<string> ReportedPages { get; } =
        Findings
            .Select(finding => finding.Detail)
            .OfType<ConditionalTargets>()
            .Where(rule => rule.FromMarkers)
            .SelectMany(rule => rule.Pages)
            .ToHashSet(StringComparer.Ordinal);
}

internal sealed record ConditionalRuleCount(string File, int Total, int Converted);

internal sealed record ConditionalRuleSummary(ValueList<ConditionalRuleCount> Counts) : UpgradeDetail;

internal sealed record EmptyConditionalRule(string RuleId) : UpgradeDetail
{
    internal UpgradeFinding Finding(LegacyRuleSet set) =>
        UpgradeFinding.Manual("layouts.conditionalEmpty", this, set.Name, [set.Configuration]);
}

internal sealed record ConditionalTargets(
    string RuleId,
    ValueList<InjectionResult> Targets,
    ConditionalFailure? Failure
) : UpgradeDetail
{
    internal bool FromMarkers =>
        Failure is null && Targets.Any(target => target.Status == InjectionStatus.PendingConversion);

    internal IEnumerable<string> Pages =>
        Targets.Select(target => target.LayoutFile).OfType<string>().Distinct(StringComparer.Ordinal);

    internal UpgradeFinding Finding(LegacyRuleSet set) =>
        UpgradeFinding.Manual(
            "layouts.conditionalTargets",
            this,
            set.Name,
            [set.Configuration, .. Pages.Select(path => UpgradeEvidence.File(path, symbol: "hidden"))]
        );
}
