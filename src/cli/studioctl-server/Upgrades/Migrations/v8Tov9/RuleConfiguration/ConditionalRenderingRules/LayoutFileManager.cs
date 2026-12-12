using System.Text.Json.Nodes;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingRules;

/// <summary>
/// Locates components in layout documents owned by a migration workspace.
/// </summary>
internal sealed class LayoutFileManager
{
    private readonly LayoutMigrationWorkspace.LayoutDocument[] _layoutFiles;

    public LayoutFileManager(LayoutMigrationWorkspace workspace, string layoutsDirectory)
    {
        _layoutFiles = workspace.DocumentsIn(layoutsDirectory).ToArray();
    }

    /// <summary>
    /// Find a component by ID across all loaded layouts
    /// </summary>
    /// <returns>Tuple of (layout document, component node) or null if not found</returns>
    public (LayoutMigrationWorkspace.LayoutDocument Document, JsonNode Component)? FindComponentById(string componentId)
    {
        foreach (var document in _layoutFiles)
        {
            foreach (var (id, component) in Components(document.Root))
            {
                if (id == componentId)
                    return (document, component);
            }
        }
        return null;
    }

    internal static IEnumerable<(string Id, JsonNode Component)> Components(JsonNode root)
    {
        if (root["data"]?["layout"]?.AsArray() is not { } layout)
            yield break;
        foreach (var component in layout)
        {
            if (component?["id"] is { } id)
                yield return (id.GetValue<string>(), component);
        }
    }
}
