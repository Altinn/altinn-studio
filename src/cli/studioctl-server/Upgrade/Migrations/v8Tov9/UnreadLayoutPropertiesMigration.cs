using System.Text.Json;
using System.Text.Json.Nodes;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal sealed record UnreadLayoutPropertiesMigrationResult(
    int FilesChanged,
    int PropertiesRemoved,
    MigrationResult Report
);

/// <summary>
/// Removes layout properties that the layout schema rejects and that app-frontend has never read, in v8 or v9:
/// <c>autocomplete</c> on Dropdown, MultipleSelect, RadioButtons and Checkboxes, <c>isCompact</c> in a Summary2
/// override (app-frontend reads it from the Summary2 itself), and on a Group that does not repeat, the
/// <c>add_button</c> and <c>add_button_full</c> texts and the <c>dataModelBindings</c> of a repeating group. v8 showed
/// such a component. Where v9 validates layouts (LocalTest, TT02 and Altinn Studio's preview), it shows a
/// configuration error in its place.
/// </summary>
/// <remarks>
/// The backend reads a group's <c>dataModelBindings</c> when it removes the data of hidden components, so the step
/// removes them only where the group can't be hidden: where neither it, a component it is in, nor its page has
/// <c>hidden</c>. Elsewhere it leaves them and says so.
/// </remarks>
internal static class UnreadLayoutPropertiesMigration
{
    private static readonly HashSet<string> _typesWithoutAutocomplete = new(StringComparer.OrdinalIgnoreCase)
    {
        "Dropdown",
        "MultipleSelect",
        "RadioButtons",
        "Checkboxes",
    };

    private static readonly string[] _repeatingGroupTexts = ["add_button", "add_button_full"];

    private static readonly string[] _childListContainers = ["tabs", "cards"];

    internal static UnreadLayoutPropertiesMigrationResult Apply(LayoutMigrationWorkspace workspace)
    {
        var findings = new List<UpgradeFinding>();
        var result = workspace.ApplyDocuments(document =>
        {
            var file = Path.GetRelativePath(workspace.UiDirectory, document.FilePath).Replace('\\', '/');
            return document.Root["data"] is JsonObject page
                ? RemoveFromPage(page, file, document.RelativePath, findings)
                : 0;
        });
        return new UnreadLayoutPropertiesMigrationResult(
            result.FilesChanged,
            result.Changes,
            new MigrationResult(findings: findings)
        );
    }

    private static int RemoveFromPage(JsonObject page, string file, string relativePath, List<UpgradeFinding> findings)
    {
        if (page["layout"] is not JsonArray layout)
            return 0;

        var components = layout.OfType<JsonObject>().ToList();
        var removed = 0;
        foreach (var component in components)
        {
            var type = Text(component["type"]);
            if (type is null)
                continue;

            if (_typesWithoutAutocomplete.Contains(type) && component.Remove("autocomplete"))
                removed++;

            if (string.Equals(type, "Summary2", StringComparison.OrdinalIgnoreCase))
                removed += RemoveIsCompactFromOverrides(component);

            if (string.Equals(type, "Group", StringComparison.OrdinalIgnoreCase) && !Repeats(component))
                removed += RemoveFromGroup(component, components, page, file, relativePath, findings);
        }

        return removed;
    }

    private static int RemoveIsCompactFromOverrides(JsonObject summary) =>
        summary["overrides"] is JsonArray overrides
            ? overrides.OfType<JsonObject>().Count(o => o.Remove("isCompact"))
            : 0;

    private static int RemoveFromGroup(
        JsonObject group,
        List<JsonObject> components,
        JsonObject page,
        string file,
        string relativePath,
        List<UpgradeFinding> findings
    )
    {
        var removed = 0;
        if (group["textResourceBindings"] is JsonObject texts)
            removed += _repeatingGroupTexts.Count(texts.Remove);

        if (group["dataModelBindings"] is null)
            return removed;

        if (page["hidden"] is null && !IsOrIsInHiddenGroup(group, components))
        {
            group.Remove("dataModelBindings");
            return removed + 1;
        }

        findings.Add(
            UpgradeFinding.Warning(
                "layouts.groupDataModelBindings",
                $"{file}: the group {Text(group["id"]) ?? "without an id"} has dataModelBindings, which a group that does "
                    + "not repeat may not have in v9. The upgrade left them, since the group can be hidden and the app "
                    + "may remove the bound data when it is. Remove them if the data of its components is enough.",
                [UpgradeEvidence.File(relativePath, symbol: "dataModelBindings")]
            )
        );
        return removed;
    }

    /// <summary>Whether the group, or a component it is in, has <c>hidden</c>.</summary>
    private static bool IsOrIsInHiddenGroup(JsonObject group, List<JsonObject> components)
    {
        var seen = new HashSet<JsonObject>(ReferenceEqualityComparer.Instance);
        for (JsonObject? current = group; current is not null && seen.Add(current); current = Parent(current))
        {
            if (current["hidden"] is not null)
                return true;
        }

        return false;

        JsonObject? Parent(JsonObject child)
        {
            var id = Text(child["id"]);
            return id is null
                ? null
                : components.FirstOrDefault(c => ChildReferences(c).Any(childId => ChildId(childId) == id));
        }
    }

    // Where the backend's layout parser finds a component's children: children (Group, RepeatingGroup, Accordion and
    // others), tabs[].children (Tabs), cards[].children (Cards) and rows[].cells[].component (Grid).
    private static IEnumerable<string> ChildReferences(JsonObject component)
    {
        var lists = new List<JsonNode?> { component["children"] };
        foreach (var key in _childListContainers)
        {
            if (component[key] is JsonArray items)
                lists.AddRange(items.OfType<JsonObject>().Select(item => item["children"]));
        }

        foreach (var list in lists.OfType<JsonArray>())
        {
            foreach (var child in list)
            {
                if (Text(child) is { } reference)
                    yield return reference;
            }
        }

        if (component["rows"] is not JsonArray rows)
            yield break;
        foreach (var row in rows.OfType<JsonObject>())
        {
            if (row["cells"] is not JsonArray cells)
                continue;
            foreach (var cell in cells.OfType<JsonObject>())
            {
                if (Text(cell["component"]) is { } reference)
                    yield return reference;
            }
        }
    }

    // A multi-page group names its children "page:id".
    private static string ChildId(string reference) =>
        reference.Contains(':', StringComparison.Ordinal) ? reference[(reference.IndexOf(':') + 1)..] : reference;

    // As the backend's layout parser: a Group repeats unless maxCount is left out or 1.
    private static bool Repeats(JsonObject group) =>
        group["maxCount"] is JsonValue maxCount && maxCount.TryGetValue<int>(out var count) && count != 1;

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;
}
