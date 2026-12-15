using System.Text.Json.Nodes;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Removes <c>labelSettings.optionalIndicator: true</c> from layout components. In v9 the app frontend
/// follows the Designsystemet pattern for required and optional fields, where every field is marked as
/// either required or optional, so the optional marker is shown by default and the setting only does
/// anything when it is <c>false</c>. An empty <c>labelSettings</c> object left behind is removed too.
/// </summary>
internal static class OptionalIndicatorLayoutMigration
{
    internal static OptionalIndicatorUpdates Apply(LayoutMigrationWorkspace workspace)
    {
        // This cleanup used to run after saving layout changes. A pending manual conversion
        // would already have made the page unreadable, just as on a subsequent run.
        var skipped = new List<AppPath>(workspace.ManualLayouts.Select(file => file.EvidencePath));
        var updated = new List<AppPath>();
        var result = workspace.ApplyDocuments(document =>
        {
            if (!document.RequiresManualConversion)
            {
                var changes = RemoveRedundantOptionalIndicators(document.Root);
                if (changes > 0)
                    updated.Add(document.EvidencePath);
                return changes;
            }

            skipped.Add(document.EvidencePath);
            return 0;
        });
        return new OptionalIndicatorUpdates(result.Changes, updated, skipped);
    }

    private static int RemoveRedundantOptionalIndicators(JsonNode node)
    {
        var propertiesRemoved = 0;
        if (node is JsonObject obj)
        {
            if (obj["labelSettings"] is JsonObject labelSettings && RemoveOptionalIndicator(labelSettings))
            {
                propertiesRemoved++;
                if (labelSettings.Count == 0)
                    obj.Remove("labelSettings");
            }

            foreach (var child in obj.Select(property => property.Value).ToList())
            {
                if (child is not null)
                    propertiesRemoved += RemoveRedundantOptionalIndicators(child);
            }
        }
        else if (node is JsonArray array)
        {
            foreach (var child in array.ToList())
            {
                if (child is not null)
                    propertiesRemoved += RemoveRedundantOptionalIndicators(child);
            }
        }

        return propertiesRemoved;
    }

    private static bool RemoveOptionalIndicator(JsonObject labelSettings)
    {
        if (
            labelSettings["optionalIndicator"] is JsonValue value
            && value.TryGetValue<bool>(out var enabled)
            && enabled
        )
        {
            return labelSettings.Remove("optionalIndicator");
        }

        return false;
    }
}

internal sealed record OptionalIndicatorUpdates(
    int Changes,
    IReadOnlyList<AppPath> UpdatedFiles,
    IReadOnlyList<AppPath> SkippedFiles
)
{
    internal int FilesChanged => UpdatedFiles.Count;
}
