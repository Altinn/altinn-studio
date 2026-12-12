using System.Text.Json.Nodes;

namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9;

/// <summary>Rewrites the removed <c>FileUploadWithTag</c> layout component to <c>FileUpload</c>.</summary>
internal static class FileUploadWithTagLayoutMigration
{
    private const string OldComponentType = "FileUploadWithTag";
    private const string NewComponentType = "FileUpload";

    internal static LayoutMutationResult Apply(LayoutMigrationWorkspace workspace) =>
        workspace.Apply(RenameLegacyComponents);

    private static int RenameLegacyComponents(JsonNode node)
    {
        var count = 0;
        if (node is JsonObject obj)
        {
            if (
                obj["type"] is JsonValue type
                && type.TryGetValue<string>(out var componentType)
                && componentType == OldComponentType
            )
            {
                obj["type"] = NewComponentType;
                count++;
            }

            foreach (var child in obj.Select(property => property.Value).ToList())
                if (child is not null)
                    count += RenameLegacyComponents(child);
        }
        else if (node is JsonArray array)
        {
            foreach (var child in array.ToList())
                if (child is not null)
                    count += RenameLegacyComponents(child);
        }

        return count;
    }
}
