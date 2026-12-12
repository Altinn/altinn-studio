using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.Models;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingRules;

/// <summary>
/// A page containing an unfinished expression cannot be edited. Match the markers to the retained
/// configuration and check which other targets are still missing without translating the rules again.
/// </summary>
internal static class PendingConditionalRules
{
    internal static IReadOnlyList<UpgradeFinding>? Recover(
        LegacyRuleSet set,
        Dictionary<string, ConditionalRenderingRule> rules,
        LayoutMigrationWorkspace workspace,
        string directory,
        IReadOnlyList<LayoutMigrationWorkspace.ManualLayout> pages
    )
    {
        if (workspace.HasUnreadableFileIn(directory))
            return null;

        var components = new HashSet<string>(StringComparer.Ordinal);
        var markers = new Dictionary<(string Rule, string Component), string>();
        foreach (var page in pages)
        {
            if (ManualRuleMarker.Inspect(page.Text) is not { } marked)
                return null;
            components.UnionWith(marked.Components);
            foreach (var marker in marked.Markers)
            {
                if (!markers.TryAdd(marker, page.RelativePath))
                    return null;
            }
        }
        try
        {
            foreach (var document in workspace.DocumentsIn(directory))
            {
                foreach (var (id, _) in LayoutFileManager.Components(document.Root))
                    components.Add(id);
            }
        }
        catch (InvalidOperationException)
        {
            // Syntactically valid JSON may still have an invalid layout or non-string IDs.
            return null;
        }

        var findings = new List<UpgradeFinding>();
        var matched = new HashSet<(string Rule, string Component)>();
        foreach (var (ruleId, rule) in rules)
        {
            if (rule is null || rule.SelectedFields?.Values.Any(field => field is null) == true)
                return null;
            if (rule.SelectedFields is not { Count: > 0 })
            {
                findings.Add(new EmptyConditionalRule(ruleId).Finding(set));
                continue;
            }

            var unresolved = new List<InjectionResult>();
            foreach (var component in rule.ComponentIds())
            {
                var marker = (ruleId, component);
                if (markers.TryGetValue(marker, out var file))
                {
                    matched.Add(marker);
                    unresolved.Add(new InjectionResult(component, InjectionStatus.PendingConversion, file));
                }
                else if (!components.Contains(component))
                    unresolved.Add(new InjectionResult(component, InjectionStatus.ComponentNotFound));
            }
            if (unresolved.Count > 0)
                findings.Add(new ConditionalTargets(ruleId, [.. unresolved], null).Finding(set));
        }

        // A changed configuration or an orphan marker still needs the whole-set warning.
        return matched.Count == markers.Count ? findings : null;
    }
}
