using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.Models;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingRules;

/// <summary>
/// A page containing an unfinished expression cannot be edited. Match the markers to the retained
/// configuration without translating the rules again.
/// </summary>
internal static class PendingConditionalRules
{
    internal static IReadOnlyList<AppPath>? Recover(
        Dictionary<string, ConditionalRenderingRule> rules,
        LayoutMigrationWorkspace workspace,
        AppPath directory,
        IReadOnlyList<LayoutMigrationWorkspace.ManualLayout> pages
    )
    {
        if (workspace.HasUnreadableFileIn(directory))
            return null;

        var markers = new Dictionary<(string Rule, string Component), AppPath>();
        foreach (var page in pages)
        {
            if (ManualRuleMarker.Inspect(page.Text) is not { } marked)
                return null;
            foreach (var marker in marked.Markers)
            {
                if (!markers.TryAdd(marker, page.EvidencePath))
                    return null;
            }
        }
        foreach (var document in workspace.DocumentsIn(directory))
        {
            if (!LayoutFileManager.HasValidComponents(document.Root))
                return null;
        }

        var matched = new HashSet<(string Rule, string Component)>();
        var markedPages = new SortedSet<AppPath>();
        foreach (var (ruleId, rule) in rules)
        {
            if (rule is null || rule.SelectedFields?.Values.Any(field => field is null) == true)
                return null;
            if (rule.SelectedFields is not { Count: > 0 })
                continue;

            foreach (var component in rule.ComponentIds())
            {
                var marker = (ruleId, component);
                if (markers.TryGetValue(marker, out var file))
                {
                    matched.Add(marker);
                    markedPages.Add(file);
                }
            }
        }

        // A changed configuration or an orphan marker still needs the whole-set warning.
        return matched.Count == markers.Count ? [.. markedPages] : null;
    }
}
