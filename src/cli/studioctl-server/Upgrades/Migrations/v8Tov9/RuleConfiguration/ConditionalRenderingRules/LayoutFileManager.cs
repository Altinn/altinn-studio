using System.Text.Json.Nodes;

namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.RuleConfiguration.ConditionalRenderingRules;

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
            var rootNode = document.Root;

            // Navigate to data.layout array
            var dataNode = rootNode["data"];
            if (dataNode == null)
                continue;

            var layoutArray = dataNode["layout"]?.AsArray();
            if (layoutArray == null)
                continue;

            // Search for component with matching id
            foreach (var component in layoutArray)
            {
                if (component == null)
                    continue;

                var idNode = component["id"];
                if (idNode == null)
                    continue;

                var id = idNode.GetValue<string>();
                if (id == componentId)
                {
                    return (document, component);
                }
            }
        }

        return null;
    }
}
