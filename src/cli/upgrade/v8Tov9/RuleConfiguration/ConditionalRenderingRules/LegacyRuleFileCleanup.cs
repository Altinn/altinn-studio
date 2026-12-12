namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingRules;

/// <summary>
/// Cleanup job that removes legacy rule files after conversion
/// </summary>
internal sealed class LegacyRuleFileCleanup
{
    private readonly string _appBasePath;

    public LegacyRuleFileCleanup(string appBasePath)
    {
        _appBasePath = appBasePath;
    }

    /// <summary>
    /// Remove legacy rule files from all layout sets
    /// </summary>
    public CleanupStatistics CleanupAllLayoutSets(
        IReadOnlySet<string>? layoutSetsToKeep = null,
        CandidateWriter edits = default
    )
    {
        var stats = new CleanupStatistics();

        var uiPath = Path.Combine(_appBasePath, "App", "ui");
        if (!Directory.Exists(uiPath))
        {
            // Try alternative path without App/ prefix
            uiPath = Path.Combine(_appBasePath, "ui");
            if (!Directory.Exists(uiPath))
            {
                return stats; // No UI directory
            }
        }

        // Enumerate all layout sets (subdirectories in ui/)
        var layoutSetDirectories = Directory.GetDirectories(uiPath);

        foreach (var layoutSetPath in layoutSetDirectories)
        {
            var layoutSetName = Path.GetFileName(layoutSetPath);
            if (layoutSetsToKeep?.Contains(layoutSetName) == true)
            {
                stats.LayoutSetsKept++;
                continue;
            }

            var config = Path.Combine(layoutSetPath, "RuleConfiguration.json");
            var handler = Path.Combine(layoutSetPath, "RuleHandler.js");
            if (File.Exists(config))
            {
                edits.Delete(config);
                stats.RuleConfigFilesDeleted++;
            }
            if (File.Exists(handler))
            {
                edits.Delete(handler);
                stats.RuleHandlerFilesDeleted++;
            }
            stats.TotalLayoutSets++;
        }
        return stats;
    }
}

internal sealed class CleanupStatistics
{
    public int TotalLayoutSets { get; set; }
    public int RuleConfigFilesDeleted { get; set; }
    public int RuleHandlerFilesDeleted { get; set; }
    public int LayoutSetsKept { get; set; }
}
