using System.Text.Json;
using System.Text.Json.Nodes;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Converts boolean <c>saveWhileTyping</c>, which v4 ignores: <c>true</c> (the default) is removed and
/// <c>false</c> becomes a long timeout, reported in one warning.
/// </summary>
internal static class SaveWhileTypingMigration
{
    private const int DisabledSaveWhileTypingTimeout = 4000;

    internal static UpgradeFinding? Apply(LayoutMigrationWorkspace workspace)
    {
        var disabledComponents = new List<LayoutComponent>();
        workspace.ApplyDocuments(document => MigrateNode(document.Root, document.RelativePath, disabledComponents));
        if (disabledComponents.Count == 0)
            return null;

        return UpgradeFinding.Changed(
            "layouts.saveWhileTyping",
            new SaveDelay(DisabledSaveWhileTypingTimeout, [.. disabledComponents]),
            evidence:
            [
                .. disabledComponents.Select(c => UpgradeEvidence.File(c.Path, symbol: "saveWhileTyping")).Distinct(),
            ]
        ) with
        {
            Severity = UpgradeSeverity.Review,
        };
    }

    private static int MigrateNode(JsonNode node, string filePath, List<LayoutComponent> disabledComponents)
    {
        var changes = 0;
        if (node is JsonObject obj)
        {
            if (MigrateComponent(obj, filePath, disabledComponents))
                changes++;

            foreach (var child in obj.Select(property => property.Value).ToList())
            {
                if (child is not null)
                    changes += MigrateNode(child, filePath, disabledComponents);
            }
        }
        else if (node is JsonArray array)
        {
            foreach (var child in array.ToList())
            {
                if (child is not null)
                    changes += MigrateNode(child, filePath, disabledComponents);
            }
        }

        return changes;
    }

    private static bool MigrateComponent(
        JsonObject component,
        string filePath,
        List<LayoutComponent> disabledComponents
    )
    {
        if (
            component["type"] is not JsonValue typeValue
            || !typeValue.TryGetValue<string>(out var type)
            || type is not ("Address" or "Input" or "TextArea")
            || component["saveWhileTyping"] is not JsonValue saveWhileTyping
        )
        {
            return false;
        }

        switch (saveWhileTyping.GetValueKind())
        {
            case JsonValueKind.True:
                component.Remove("saveWhileTyping");
                return true;
            case JsonValueKind.False:
                component["saveWhileTyping"] = DisabledSaveWhileTypingTimeout;
                disabledComponents.Add(LayoutComponent.From(filePath, type, component));
                return true;
            default:
                return false;
        }
    }
}
