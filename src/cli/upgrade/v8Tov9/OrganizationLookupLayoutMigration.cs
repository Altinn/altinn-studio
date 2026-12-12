using System.Text.Json.Nodes;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal static class OrganizationLookupLayoutMigration
{
    private const string OldComponentType = "OrganisationLookup";
    private const string NewComponentType = "OrganizationLookup";
    private const string OldOrganizationNumberBinding = "organisation_lookup_orgnr";
    private const string OldOrganizationNameBinding = "organisation_lookup_name";

    public static async Task<int> Migrate(string projectFolder, CandidateWriter edits = default)
    {
        var workspace = await LayoutMigrationWorkspace.Load(projectFolder);
        if (workspace is null)
        {
            UpgradeConsole.Skip("No UI directory found");
            return 0;
        }

        var result = Apply(workspace);
        await workspace.Save(edits);

        if (result.FilesChanged == 0)
        {
            UpgradeConsole.Skip("No OrganisationLookup contract tokens found");
        }

        return 0;
    }

    internal static LayoutMutationResult Apply(LayoutMigrationWorkspace workspace) =>
        workspace.ApplyDocuments(document =>
            RenameLegacyContract(
                document.Root,
                reason => workspace.Conflicts.Add(new LayoutFileIssue(document.FilePath, reason))
            )
        );

    private static int RenameLegacyContract(JsonNode node, Action<string> reportConflict)
    {
        var changes = 0;
        if (node is JsonObject obj)
        {
            if (HasLookupComponentType(obj, out var isLegacyComponent))
            {
                if (obj["dataModelBindings"] is JsonObject existingBindings)
                {
                    foreach (
                        var (oldKey, newKey) in new[]
                        {
                            (OldOrganizationNumberBinding, "organization_lookup_orgnr"),
                            (OldOrganizationNameBinding, "organization_lookup_name"),
                        }
                    )
                    {
                        if (existingBindings.ContainsKey(oldKey) && existingBindings.ContainsKey(newKey))
                        {
                            reportConflict(
                                $"Cannot rename '{oldKey}' to '{newKey}' because both properties exist. The component was left unchanged."
                            );
                            return 0;
                        }
                    }
                }
                if (isLegacyComponent)
                {
                    obj["type"] = NewComponentType;
                    changes++;
                }
                if (obj["dataModelBindings"] is JsonObject bindings)
                {
                    changes += RenameProperty(
                        bindings,
                        OldOrganizationNumberBinding,
                        "organization_lookup_orgnr",
                        reportConflict
                    );
                    changes += RenameProperty(
                        bindings,
                        OldOrganizationNameBinding,
                        "organization_lookup_name",
                        reportConflict
                    );
                }
            }

            foreach (var child in obj.Select(property => property.Value).ToList())
            {
                if (child is not null)
                    changes += RenameLegacyContract(child, reportConflict);
            }
        }
        else if (node is JsonArray array)
        {
            foreach (var child in array.ToList())
            {
                if (child is not null)
                    changes += RenameLegacyContract(child, reportConflict);
            }
        }

        return changes;
    }

    private static bool HasLookupComponentType(JsonObject obj, out bool isLegacyComponent)
    {
        isLegacyComponent = false;
        if (obj["type"] is not JsonValue type || !type.TryGetValue<string>(out var componentType))
            return false;

        isLegacyComponent = componentType == OldComponentType;
        return isLegacyComponent || componentType == NewComponentType;
    }

    private static int RenameProperty(JsonObject obj, string oldName, string newName, Action<string> reportConflict)
    {
        if (!obj.TryGetPropertyValue(oldName, out var value))
            return 0;
        if (obj.ContainsKey(newName))
        {
            reportConflict($"Cannot rename layout property '{oldName}' to '{newName}' because both properties exist.");
            return 0;
        }

        obj.Remove(oldName);
        obj[newName] = value?.DeepClone();
        return 1;
    }
}
