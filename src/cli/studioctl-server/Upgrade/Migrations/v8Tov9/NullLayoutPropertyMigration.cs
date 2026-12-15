using System.Text.Json.Nodes;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Removes component properties whose value is <c>null</c>, such as <c>"hidden": null</c> or a Summary2
/// override's <c>"hidden": null</c>. app-frontend reads such a property as if it were left out. The layout
/// schema takes no <c>null</c> in a property that is not an expression, and app-frontend's layout validator
/// took none in an expression property either, so where v9 validates layouts (LocalTest, TT02, Altinn
/// Studio's preview), app-frontend showed a configuration error in place of the component. v8 showed the
/// component there, and production, which does not validate layouts, shows it in both. Left out, the
/// property reads the same.
/// </summary>
/// <remarks>
/// The migration goes into every object in a component, also inside arrays, such as <c>options</c>,
/// Grid <c>rows</c>, Summary2 <c>overrides</c> or Tabs <c>tabs</c>. A <c>null</c> inside an expression is a
/// value and stays: an expression is an array that holds no objects, and the migration removes only
/// properties of objects. The places where <c>null</c> is a value stay too: a Grid cell that is
/// <c>null</c>, which is an empty cell, and an option's <c>value</c>. A Summary2 override's <c>"hidden": null</c>
/// becomes <c>false</c>, since it can show a component that the override for its type hides. A page's own <c>hidden</c> stays,
/// since v9 does not validate it and reads <c>null</c> as shown. A Custom component passes the properties
/// the schema does not name on to its web component as they are, so only the ones it names are changed.
/// </remarks>
internal static class NullLayoutPropertyMigration
{
    // The properties the layout schema names for a Custom component. It takes any other property, null too.
    private static readonly HashSet<string> _customComponentProperties = new(StringComparer.Ordinal)
    {
        "id",
        "type",
        "tagName",
        "hidden",
        "required",
        "readOnly",
        "textResourceBindings",
        "dataModelBindings",
        "grid",
        "pageBreak",
        "showValidations",
        "renderAsSummary",
        "forceShowInSummary",
        "removeWhenHidden",
    };

    internal static LayoutMutationResult Apply(LayoutMigrationWorkspace workspace) =>
        workspace.Apply(RemoveFromComponents);

    private static int RemoveFromComponents(JsonNode root)
    {
        if (root["data"]?["layout"] is not JsonArray components)
            return 0;

        return components.OfType<JsonObject>().Sum(RemoveFromComponent);
    }

    private static int RemoveFromComponent(JsonObject component)
    {
        if (component["type"] is JsonValue type && type.TryGetValue(out string? name) && name == "Custom")
            return RemoveNulls(component, array: null, only: _customComponentProperties);

        return RemoveNulls(component, array: null);
    }

    // array names the array the object is an item of, if any.
    private static int RemoveNulls(JsonObject obj, string? array, HashSet<string>? only = null)
    {
        var removed = 0;
        foreach (var (name, value) in obj.ToList())
        {
            if (only is not null && !only.Contains(name))
                continue;

            switch (value)
            {
                case null when array == "options" && name == "value":
                    break;
                // A Summary2 override for one component replaces, key by key, the override for its type, so
                // "hidden": null shows a component that its type's override hides. app-frontend reads hidden as
                // true or false, so false keeps that, where leaving it out would hide the component.
                case null when array == "overrides" && name == "hidden":
                    obj[name] = false;
                    removed++;
                    break;
                case null:
                    obj.Remove(name);
                    removed++;
                    break;
                case JsonObject child:
                    removed += RemoveNulls(child, array: null);
                    break;
                case JsonArray items:
                    removed += RemoveNulls(items, array: name);
                    break;
            }
        }

        return removed;
    }

    // Goes into the objects of an array, and of the arrays in it. A null item stays: it is a value in an
    // expression, or an empty Grid cell.
    private static int RemoveNulls(JsonArray items, string? array) =>
        items.Sum(item =>
            item switch
            {
                JsonObject obj => RemoveNulls(obj, array),
                JsonArray nested => RemoveNulls(nested, array: null),
                _ => 0,
            }
        );
}
