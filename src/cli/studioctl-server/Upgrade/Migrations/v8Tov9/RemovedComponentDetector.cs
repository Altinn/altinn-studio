using System.Text.Json.Nodes;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Reports layout components that v9 no longer has. The right replacement depends on where the app gets its
/// rows and whether users edit them, so the components stay in place for the app team to replace.
/// </summary>
internal static class RemovedComponentDetector
{
    private static readonly (string Type, string Replacement)[] _removedComponents =
    [
        (
            "SimpleTable",
            "Use `RepeatingGroup` for rows in the data model. For rows from another source, such as an external API, use `List` with `secure` set to `true` and an `IInstanceDataListProvider` in the app code."
        ),
        ("AddToList", "Use `RepeatingGroup`, which lets users add rows."),
    ];

    internal static IReadOnlyList<UpgradeFinding> Detect(LayoutMigrationWorkspace workspace)
    {
        var usages = workspace
            .Documents.SelectMany(document =>
                Components(document.Root)
                    .Select(component => (document.RelativePath, Type: Type(component), Component: component))
            )
            .ToLookup(usage => usage.Type, StringComparer.OrdinalIgnoreCase);

        var findings = new List<UpgradeFinding>();
        foreach (var (type, replacement) in _removedComponents)
        {
            var files = usages[type].GroupBy(usage => usage.RelativePath, StringComparer.Ordinal).ToList();
            if (files.Count == 0)
                continue;

            // Only the file name stays the same through the subsequent task-folder moves.
            var locations = files.Select(file =>
                $"{Path.GetFileName(file.Key)} ({string.Join(", ", file.Select(usage => $"'{LayoutMigrationWorkspace.ComponentId(usage.Component) ?? "<missing id>"}'"))})"
            );
            findings.Add(
                UpgradeFinding.Manual(
                    "layouts.removedComponent",
                    $"v9 no longer has the component `{type}`: {string.Join(", ", locations)}. {replacement}",
                    [.. files.Select(file => UpgradeEvidence.File(file.Key, symbol: type))]
                )
            );
        }

        return findings;
    }

    private static IEnumerable<JsonObject> Components(JsonNode root) =>
        root is JsonObject page && page["data"] is JsonObject data && data["layout"] is JsonArray layout
            ? layout.OfType<JsonObject>()
            : [];

    private static string Type(JsonObject component) =>
        component["type"] is JsonValue value && value.TryGetValue<string>(out var type) ? type : "";
}
