using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal static class InvalidValidationMaskMigration
{
    // During upgrade the shared document pass already handled page layouts. The standalone migration
    // also covers pages in a project that has no layout workspace.
    internal static async Task<MigrationResult> Plan(
        string projectFolder,
        CancellationToken token,
        bool settingsOnly = false
    )
    {
        var ui = UpgradeApp.UiDirectory(projectFolder);
        if (!Directory.Exists(ui))
            return new MigrationResult(findings: [UpgradeFinding.Skip("validation.noUi", "No UI directory found")]);

        var edits = new List<WorkspaceEdit>();
        var findings = new List<UpgradeFinding>();
        var pattern = settingsOnly ? AppPaths.TaskSettingsFileName : "*.json";
        foreach (var file in Directory.EnumerateFiles(ui, pattern, SearchOption.AllDirectories))
        {
            if (
                Path.GetFileName(file) != AppPaths.TaskSettingsFileName
                && (settingsOnly || Path.GetFileName(Path.GetDirectoryName(file)) != AppPaths.LayoutsFolderName)
            )
                continue;

            var bytes = await File.ReadAllBytesAsync(file, token);
            if (!AppFile.TryDecodeUtf8(bytes, out var decoded))
                throw new InvalidDataException($"Save {file} as UTF-8 before upgrading.");
            var migrated = AddInvalidMask(decoded.Text);
            if (migrated == decoded.Text)
                continue;

            edits.Add(AppFile.ReplaceSource(file, bytes, migrated));
            var site = UpgradeEvidence.File(UpgradeEvidence.Relative(projectFolder, file), symbol: "Invalid");
            var displayFile = Path.Join(projectFolder, site.Path.Replace('/', Path.DirectorySeparatorChar));
            findings.Add(
                UpgradeFinding.Changed(
                    "validation.addedInvalid",
                    $"Added Invalid to explicit Schema validation lists in {displayFile}",
                    [site]
                )
            );
        }
        if (findings.Count == 0)
            findings.Add(UpgradeFinding.Skip("validation.masksCurrent", "No Schema validation lists require Invalid"));
        return new MigrationResult(findings: findings, edits: edits);
    }

    internal static LayoutMutationResult Apply(LayoutMigrationWorkspace workspace) =>
        workspace.Apply(node => AddInvalidMasks(node, null, null));

    private static int AddInvalidMasks(JsonNode node, string? propertyName, string? parentProperty)
    {
        var changes = 0;
        if (node is JsonObject obj)
        {
            foreach (var property in obj)
            {
                if (property.Value is not null)
                    changes += AddInvalidMasks(property.Value, property.Key, propertyName);
            }
        }
        else if (node is JsonArray array)
        {
            if (IsValidationList(propertyName, parentProperty))
            {
                var schemaIndex = -1;
                var hasInvalid = false;
                for (var index = 0; index < array.Count; index++)
                {
                    if (array[index] is not JsonValue value || !value.TryGetValue<string>(out var mask))
                        continue;
                    if (mask == "Schema" && schemaIndex < 0)
                        schemaIndex = index;
                    hasInvalid |= mask == "Invalid";
                }
                if (schemaIndex >= 0 && !hasInvalid)
                {
                    array.Insert(schemaIndex + 1, JsonValue.Create("Invalid"));
                    changes++;
                }
            }
            foreach (var child in array)
            {
                if (child is not null)
                    changes += AddInvalidMasks(child, null, propertyName);
            }
        }
        return changes;
    }

    private static bool IsValidationList(string? propertyName, string? parentProperty) =>
        propertyName is "showValidations" or "validateOnSaveRow"
        || propertyName == "show"
            && parentProperty
                is "validation"
                    or "validationOnNavigation"
                    or "validateOnNext"
                    or "validateOnPrevious"
                    or "validateOnForward"
                    or "validateOnBackward";

    private static string AddInvalidMask(string content)
    {
        var utf8 = Encoding.UTF8.GetBytes(content);
        var reader = new Utf8JsonReader(
            utf8,
            new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }
        );
        if (!reader.Read())
            throw new JsonException("UI file does not contain JSON");

        var insertions = new List<int>();
        FindInsertions(ref reader, null, null, insertions);
        // Read through the end to reject extra content before writing any changes.
        if (reader.Read())
            throw new JsonException("Unexpected content after the UI JSON value");
        if (insertions.Count == 0)
            return content;

        using var output = new MemoryStream();
        var offset = 0;
        foreach (var insertion in insertions.Order())
        {
            output.Write(utf8, offset, insertion - offset);
            output.Write(", \"Invalid\""u8);
            offset = insertion;
        }
        output.Write(utf8, offset, utf8.Length - offset);
        return Encoding.UTF8.GetString(output.ToArray());
    }

    private static void FindInsertions(
        ref Utf8JsonReader reader,
        string? propertyName,
        string? parentProperty,
        ICollection<int> insertions
    )
    {
        if (reader.TokenType == JsonTokenType.StartObject)
        {
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var name = reader.GetString();
                if (!reader.Read())
                    throw new JsonException("Expected a property value");
                FindInsertions(ref reader, name, propertyName, insertions);
            }
        }
        else if (reader.TokenType == JsonTokenType.StartArray)
        {
            var isValidationList = IsValidationList(propertyName, parentProperty);
            int? schemaEnd = null;
            var hasInvalid = false;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                if (isValidationList && reader.TokenType == JsonTokenType.String)
                {
                    var value = reader.GetString();
                    if (value == "Schema")
                        schemaEnd ??= checked((int)reader.BytesConsumed);
                    hasInvalid |= value == "Invalid";
                }
                FindInsertions(ref reader, null, propertyName, insertions);
            }
            if (schemaEnd is { } end && !hasInvalid)
                insertions.Add(end);
        }
    }
}
