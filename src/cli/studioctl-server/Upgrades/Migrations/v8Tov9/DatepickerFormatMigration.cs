using System.Text.Json;
using System.Text.Json.Nodes;

namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9;

/// <summary>
/// Rewrites legacy (moment.js style) Datepicker <c>format</c> values to the Unicode tokens v9
/// requires (e.g. <c>DD.MM.YYYY</c> → <c>dd.MM.yyyy</c>) under <c>App/ui/**/layouts</c>. The v8
/// frontend silently accepted the legacy tokens; v9 does not.
/// </summary>
internal static class DatepickerFormatMigration
{
    private const string ComponentType = "Datepicker";

    private static readonly IReadOnlyDictionary<string, string> _legacyFormats = new Dictionary<string, string>(
        StringComparer.Ordinal
    )
    {
        ["DD.MM.YYYY"] = "dd.MM.yyyy",
        ["DD/MM/YYYY"] = "dd/MM/yyyy",
        ["YYYY-MM-DD"] = "yyyy-MM-dd",
    };

    internal static LayoutMutationResult Apply(LayoutMigrationWorkspace workspace) =>
        workspace.Apply(ReplaceLegacyFormats);

    private static int ReplaceLegacyFormats(JsonNode node)
    {
        var replaced = 0;
        if (
            node is JsonObject obj
            && obj["type"] is JsonValue typeValue
            && typeValue.TryGetValue<string>(out var type)
            && type == ComponentType
            && obj["format"] is JsonValue formatValue
            && formatValue.TryGetValue<string>(out var format)
            && _legacyFormats.TryGetValue(format, out var newFormat)
        )
        {
            obj["format"] = newFormat;
            replaced++;
        }

        foreach (var child in GetChildren(node))
            replaced += ReplaceLegacyFormats(child);

        return replaced;
    }

    private static IEnumerable<JsonNode> GetChildren(JsonNode node) =>
        node switch
        {
            JsonObject obj => obj.Select(property => property.Value).OfType<JsonNode>(),
            JsonArray array => array.OfType<JsonNode>(),
            _ => [],
        };
}
