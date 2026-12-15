using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal sealed record ComponentFormPropertiesMigrationResult(
    int FilesChanged,
    int PropertiesRemoved,
    MigrationResult Report
);

/// <summary>
/// Removes <c>required</c> and <c>readOnly</c> properties from known components that no longer
/// support them in v9. For count-based components, retain conflicting requirements so the
/// evidence and the request for a decision survive a rerun.
/// </summary>
internal static class ComponentFormPropertiesMigration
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

    internal static ComponentFormPropertiesMigrationResult Apply(LayoutMigrationWorkspace workspace)
    {
        var findings = new List<UpgradeFinding>();
        var result = workspace.ApplyDocuments(document =>
            MigrateComponents(document.Root, document.EvidencePath, workspace.App, findings)
        );
        return new ComponentFormPropertiesMigrationResult(
            result.FilesChanged,
            result.Changes,
            new MigrationResult(findings: findings)
        );
    }

    private static int MigrateComponents(
        JsonNode node,
        AppPath evidencePath,
        UpgradeApp app,
        List<UpgradeFinding> findings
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
                if (RequiredConflict(component, type, requiredNode, app) is { } reason)
                {
                    var path = evidencePath.RelativeTo(AppPath.Parse(AppPaths.Ui))?.Value ?? evidencePath.Value;
                    var id = LayoutMigrationWorkspace.ComponentId(component) ?? "<missing id>";
                    findings.Add(
                        UpgradeFinding.Manual(
                            "layouts.minimum",
                            $"{path}: {type} '{id}' {reason} Kept `required` for review. Set the intended minimum, then remove `required`.",
                            [UpgradeEvidence.File(evidencePath, symbol: "required")]
                        )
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

    private static string? RequiredConflict(JsonObject component, string type, JsonNode? requiredNode, UpgradeApp app)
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
        string? dataType = null;
        var defaulted = false;
        if (type == "Subform")
        {
            if (!TryGetSubformMinimum(app, component, out dataType, out minimum))
                return $"could not resolve `minCount` through `layoutSet`, {AppPaths.TaskSettingsFileName} and {AppPaths.ProjectRelative(AppPaths.Metadata)}.";
        }
        else if (!component.TryGetPropertyValue(property, out var minimumNode))
        {
            minimum = 0;
            defaulted = true;
        }
        else if (minimumNode is not JsonValue value || !value.TryGetValue(out minimum))
            return $"has a `{property}` value that cannot be compared to `required` automatically.";

        if ((minimum > 0) == required)
            return null;

        string source;
        if (dataType is not null)
            source = $"`{property}` for data type '{dataType}' in {AppPaths.ProjectRelative(AppPaths.Metadata)}";
        else
            source = defaulted ? $"the default `{property}`" : $"`{property}`";
        return $"has conflicting requiredness. `required` is {required.ToString().ToLowerInvariant()} but {source} is {minimum}.";
    }

    private static bool TryGetSubformMinimum(UpgradeApp app, JsonObject component, out string dataType, out int minimum)
    {
        dataType = "";
        minimum = 0;
        if (
            component["layoutSet"] is not JsonValue layoutSetValue
            || !layoutSetValue.TryGetValue<string>(out var layoutSet)
            || string.IsNullOrWhiteSpace(layoutSet)
            || !app.UiPath.TryCombine(layoutSet, out var layoutSetPath)
        )
            return false;

        var settingsPath = layoutSetPath.Combine(AppPaths.TaskSettingsFileName);
        string? defaultDataType;
        try
        {
            if (app.Read(settingsPath) is not { } settingsFile)
                return false;
            defaultDataType = V9TaskSettingsDocument.Parse(settingsFile.Bytes)?.DefaultDataType;
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }

        if (defaultDataType is null)
            return false;

        dataType = defaultDataType;
        var metadataPath = app.InApp(AppPaths.ProjectRelative(AppPaths.Metadata));
        var metadata = ReadJsonObject(app, metadataPath);
        var definition = (metadata?["dataTypes"] as JsonArray)
            ?.OfType<JsonObject>()
            .FirstOrDefault(dt =>
                dt["id"] is JsonValue idValue && idValue.TryGetValue<string>(out var id) && id == defaultDataType
            );
        return definition?["minCount"] is JsonValue minimumValue && minimumValue.TryGetValue(out minimum);
    }

    private static JsonObject? ReadJsonObject(UpgradeApp app, AppPath path)
    {
        try
        {
            if (app.Read(path) is not { } file || !file.TryDecodeUtf8(out var decoded))
                return null;
            return JsonNode.Parse(
                    decoded.Text,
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
