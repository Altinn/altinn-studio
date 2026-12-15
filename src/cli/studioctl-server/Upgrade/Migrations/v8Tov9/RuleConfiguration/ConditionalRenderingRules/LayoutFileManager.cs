using System.Text.Json.Nodes;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingRules;

/// <summary>
/// Locates components in layout documents owned by a migration workspace.
/// </summary>
internal sealed class LayoutFileManager
{
    private readonly LayoutMigrationWorkspace.LayoutDocument[] _layoutFiles;

    public LayoutFileManager(LayoutMigrationWorkspace workspace, AppPath layoutsDirectory)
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

    internal static bool HasValidComponents(JsonNode root)
    {
        if (root is not JsonObject rootObj)
            return false;
        if (!rootObj.TryGetPropertyValue("data", out var dataNode) || dataNode is null)
            return true;
        if (dataNode is not JsonObject dataObj)
            return false;
        if (!dataObj.TryGetPropertyValue("layout", out var layoutNode) || layoutNode is null)
            return true;
        if (layoutNode is not JsonArray layout)
            return false;
        foreach (var component in layout)
        {
            if (component is null)
                continue;
            if (component is not JsonObject componentObj)
                return false;
            if (
                componentObj.TryGetPropertyValue("id", out var idNode)
                && idNode is not null
                && (idNode is not JsonValue idValue || !idValue.TryGetValue<string>(out _))
            )
                return false;
        }
        return true;
    }
}
