using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Common.Domain.App;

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
        var disabledComponents = new List<(AppPath Path, string Type, string? Id)>();
        workspace.ApplyDocuments(document => MigrateNode(document.Root, document.EvidencePath, disabledComponents));
        if (disabledComponents.Count == 0)
            return null;

        // Only the file name stays the same through the subsequent task-folder moves.
        var locations = disabledComponents
            .GroupBy(component => component.Path)
            .Select(file =>
                $"{file.Key.FileName} ({string.Join(", ", file.Select(component => $"{component.Type} '{component.Id ?? "<unknown>"}'"))})"
            );
        var message =
            $"`saveWhileTyping` was set to `false` on {disabledComponents.Count} component(s): "
            + $"{string.Join(", ", locations)}. Boolean values are no longer supported, so they were set to "
            + $"{DisabledSaveWhileTypingTimeout} milliseconds to wait considerably longer before saving while the "
            + "user types than the default of 400 milliseconds. To further reduce the number of automatic saves, "
            + "set `autoSaveBehavior` to `onChangePage`, either for all tasks in App/ui/Settings.json or for one "
            + "task under `pages` in App/ui/<task>/Settings.json.";
        return UpgradeFinding.Warning(
            "layouts.saveWhileTyping",
            message,
            [.. disabledComponents.Select(c => UpgradeEvidence.File(c.Path, symbol: "saveWhileTyping")).Distinct()]
        );
    }

    private static int MigrateNode(
        JsonNode node,
        AppPath filePath,
        List<(AppPath Path, string Type, string? Id)> disabledComponents
    )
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
        AppPath filePath,
        List<(AppPath Path, string Type, string? Id)> disabledComponents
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
                disabledComponents.Add((filePath, type, LayoutMigrationWorkspace.ComponentId(component)));
                return true;
            default:
                return false;
        }
    }
}
