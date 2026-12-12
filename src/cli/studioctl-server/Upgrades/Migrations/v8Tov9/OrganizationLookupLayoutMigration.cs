using System.Text.Json.Nodes;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal static class OrganizationLookupLayoutMigration
{
    private const string OldComponentType = "OrganisationLookup";
    private const string NewComponentType = "OrganizationLookup";
    private const string OldOrganizationNumberBinding = "organisation_lookup_orgnr";
    private const string OldOrganizationNameBinding = "organisation_lookup_name";

    internal static LayoutMutationResult Apply(LayoutMigrationWorkspace workspace) =>
        workspace.ApplyDocuments(document =>
            RenameLegacyContract(
                document.Root,
                conflict => workspace.Conflicts.Add(conflict.Finding(document.RelativePath))
            )
        );

    private static int RenameLegacyContract(JsonNode node, Action<BindingConflict> reportConflict)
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
                            reportConflict(new BindingConflict(oldKey, newKey));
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
                    changes += RenameProperty(bindings, OldOrganizationNumberBinding, "organization_lookup_orgnr");
                    changes += RenameProperty(bindings, OldOrganizationNameBinding, "organization_lookup_name");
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

    private static int RenameProperty(JsonObject obj, string oldName, string newName)
    {
        if (!obj.TryGetPropertyValue(oldName, out var value))
            return 0;
        // Both pairs were checked before any part of this component was changed.
        obj.Remove(oldName);
        obj[newName] = value?.DeepClone();
        return 1;
    }
}
