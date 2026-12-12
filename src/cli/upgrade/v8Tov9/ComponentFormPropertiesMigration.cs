using System.Text.Json;
using System.Text.Json.Nodes;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal sealed record ComponentFormPropertiesMigrationResult(
    int FilesChanged,
    int PropertiesRemoved,
    MigrationResult Messages
);

/// <summary>
/// Removes <c>required</c> and <c>readOnly</c> properties from known components that no longer
/// support them in v9. For count-based components, retain conflicting requirements so the
/// evidence and the request for a decision survive a rerun.
/// </summary>
internal sealed class ComponentFormPropertiesMigration(string projectFolder)
{
    private static readonly HashSet<string> _knownUnsupportedRequiredComponentTypes = new(StringComparer.Ordinal)
    {
        "Accordion",
        "AccordionGroup",
        "ActionButton",
        "AddToList",
        "Alert",
        "AttachmentList",
        "Audio",
        "Button",
        "ButtonGroup",
        "Cards",
        "CustomButton",
        "Date",
        "Divider",
        "FileUpload",
        "FileUploadWithTag",
        "Grid",
        "Group",
        "Heading",
        "IFrame",
        "Image",
        "InstanceInformation",
        "InstantiationButton",
        "Link",
        "NavigationBar",
        "NavigationButtons",
        "Number",
        "Option",
        "Panel",
        "Paragraph",
        "Payment",
        "PaymentDetails",
        "PDFPreviewButton",
        "PrintButton",
        "RepeatingGroup",
        "SigneeList",
        "SimpleTable",
        "SigningActions",
        "SigningDocumentList",
        "Subform",
        "Summary",
        "Summary2",
        "Tabs",
        "Text",
        "Video",
    };

    private static readonly HashSet<string> _knownUnsupportedReadOnlyComponentTypes = new(StringComparer.Ordinal)
    {
        "AddToList",
        "List",
        "SimpleTable",
        "Subform",
    };

    public async Task<ComponentFormPropertiesMigrationResult> Migrate(CandidateWriter edits = default)
    {
        var workspace = await LayoutMigrationWorkspace.Load(projectFolder);
        if (workspace is null)
            return new ComponentFormPropertiesMigrationResult(0, 0, new MigrationResult());

        var result = Apply(workspace);
        await workspace.Save(edits);
        return result;
    }

    internal static ComponentFormPropertiesMigrationResult Apply(LayoutMigrationWorkspace workspace)
    {
        var messages = new List<UpgradeMessage>();
        var result = workspace.ApplyDocuments(document =>
        {
            var relativePath = Path.GetRelativePath(workspace.UiDirectory, document.FilePath).Replace('\\', '/');
            return MigrateComponents(document.Root, relativePath, workspace.UiDirectory, messages);
        });
        return new ComponentFormPropertiesMigrationResult(
            result.FilesChanged,
            result.Changes,
            new MigrationResult(messages)
        );
    }

    private static int MigrateComponents(
        JsonNode node,
        string fileName,
        string uiDirectory,
        List<UpgradeMessage> messages
    )
    {
        if (
            node is not JsonObject root
            || root["data"] is not JsonObject data
            || data["layout"] is not JsonArray components
        )
            return 0;

        var propertiesRemoved = 0;
        foreach (var component in components.OfType<JsonObject>())
        {
            if (component["type"] is not JsonValue typeValue || !typeValue.TryGetValue<string>(out var type))
                continue;

            if (
                _knownUnsupportedRequiredComponentTypes.Contains(type)
                && component.TryGetPropertyValue("required", out var requiredNode)
            )
            {
                if (RequiredConflict(component, type, requiredNode, uiDirectory) is { } conflict)
                {
                    var componentId =
                        component["id"] is JsonValue value && value.TryGetValue<string>(out var id)
                            ? id
                            : "<missing id>";
                    messages.Todo(
                        $"{fileName}: {type} '{componentId}' {conflict} "
                            + "Kept `required` for review. Set the intended minimum, then remove `required`."
                    );
                }
                else
                {
                    component.Remove("required");
                    propertiesRemoved++;
                }
            }

            if (_knownUnsupportedReadOnlyComponentTypes.Contains(type) && component.Remove("readOnly"))
                propertiesRemoved++;
        }

        return propertiesRemoved;
    }

    private static string? RequiredConflict(
        JsonObject component,
        string type,
        JsonNode? requiredNode,
        string uiDirectory
    )
    {
        var property = type switch
        {
            "FileUpload" or "FileUploadWithTag" => "minNumberOfAttachments",
            "RepeatingGroup" or "Subform" => "minCount",
            _ => null,
        };
        if (property is null)
            return null;

        if (requiredNode is JsonArray)
            return $"uses an expression for `required`. Check whether `{property}` enforces the same condition.";
        if (requiredNode is not JsonValue requiredValue || !requiredValue.TryGetValue<bool>(out var required))
            return null;

        int minimum;
        string description;
        if (type == "Subform")
        {
            if (!TryGetSubformMinimum(uiDirectory, component, out var dataType, out minimum))
                return "could not resolve `minCount` through `layoutSet`, Settings.json and config/applicationmetadata.json.";
            description = $"`minCount` for data type '{dataType}' in config/applicationmetadata.json";
        }
        else if (!component.TryGetPropertyValue(property, out var minimumNode))
        {
            minimum = 0;
            description = $"the default `{property}`";
        }
        else
        {
            if (minimumNode is not JsonValue value || !value.TryGetValue(out minimum))
                return $"has a `{property}` value that cannot be compared to `required` automatically.";
            description = $"`{property}`";
        }

        if ((minimum > 0) == required)
            return null;

        return $"has conflicting requiredness. `required` is {required.ToString().ToLowerInvariant()} but {description} is {minimum}.";
    }

    private static bool TryGetSubformMinimum(
        string uiDirectory,
        JsonObject component,
        out string dataType,
        out int minimum
    )
    {
        dataType = "";
        minimum = 0;
        if (
            component["layoutSet"] is not JsonValue layoutSetValue
            || !layoutSetValue.TryGetValue<string>(out var layoutSet)
            || string.IsNullOrWhiteSpace(layoutSet)
            || layoutSet.IndexOfAny(Path.GetInvalidPathChars()) >= 0
        )
            return false;

        var settingsPath = Path.Combine(uiDirectory, layoutSet, "Settings.json");
        var relativePath = Path.GetRelativePath(uiDirectory, settingsPath);
        if (
            Path.IsPathRooted(relativePath)
            || relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        )
            return false;

        var settings = ReadJsonObject(settingsPath);
        if (
            settings?["defaultDataType"] is not JsonValue dataTypeValue
            || !dataTypeValue.TryGetValue<string>(out var defaultDataType)
            || string.IsNullOrWhiteSpace(defaultDataType)
        )
            return false;

        dataType = defaultDataType;
        var metadataPath = Path.Combine(uiDirectory, "..", "config", "applicationmetadata.json");
        var metadata = ReadJsonObject(metadataPath);
        var definition = (metadata?["dataTypes"] as JsonArray)
            ?.OfType<JsonObject>()
            .FirstOrDefault(dt =>
                dt["id"] is JsonValue idValue && idValue.TryGetValue<string>(out var id) && id == defaultDataType
            );
        return definition?["minCount"] is JsonValue minimumValue && minimumValue.TryGetValue(out minimum);
    }

    private static JsonObject? ReadJsonObject(string path)
    {
        try
        {
            return JsonNode.Parse(
                    File.ReadAllText(path),
                    new JsonNodeOptions { PropertyNameCaseInsensitive = true },
                    new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }
                ) as JsonObject;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
