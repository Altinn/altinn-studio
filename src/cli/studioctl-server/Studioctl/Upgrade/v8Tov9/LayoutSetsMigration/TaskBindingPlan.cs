using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.LayoutSetsMigration;

/// <summary>
/// Prepare every replacement before moving any layout folder. A missing source binding is recoverable
/// while layout-sets.json still exists. Once removed, the task folder alone cannot tell us what was lost.
/// </summary>
internal sealed class TaskBindingPlan
{
    private const string Metadata = "config/applicationmetadata.json";
    private const string Process = "config/process/process.bpmn";

    private sealed record SettingsEdit(byte[]? Expected, byte[] Proposed);

    private readonly Dictionary<string, SettingsEdit> _settings = new(StringComparer.Ordinal);
    private readonly List<UpgradeFinding> _findings = [];

    public IReadOnlyList<UpgradeFinding> Findings => _findings;

    public static TaskBindingPlan Prepare(
        string projectFolder,
        string uiPath,
        IEnumerable<LayoutSetMigrationPlan> plans
    )
    {
        var result = new TaskBindingPlan();
        var metadataPath = AppFiles.Resolve(projectFolder, Metadata);
        var dataTypes = metadataPath is null ? null : ReadDataTypes(metadataPath);
        var tasks = ReadTaskTypes(projectFolder);
        foreach (var plan in plans)
        {
            var source = ReadSettings(plan.SourcePath);
            foreach (var id in plan.DestinationIds)
            {
                var target = id == plan.SourceId ? source : ReadSettings(Path.Combine(uiPath, id));
                var current = target ?? source;
                var settingsId = target is null ? plan.SourceId : id;
                var issue = CheckMapping(plan, id, tasks.GetValueOrDefault(id), dataTypes, metadataPath is not null);
                if (issue is not null)
                {
                    result._findings.Add(issue);
                    continue;
                }

                try
                {
                    var proposed = SetDefaultDataType(current, plan.DataType, plan.Type);
                    // Only resume a partial copy if its settings preserve all source content.
                    if (
                        source is not null
                        && target is not null
                        && !ReferenceEquals(source, target)
                        && !SetDefaultDataType(source, plan.DataType, plan.Type).AsSpan().SequenceEqual(proposed)
                    )
                    {
                        throw new InvalidDataException();
                    }
                    if (proposed is not null)
                        result._settings.Add(id, new SettingsEdit(current, proposed));
                }
                catch (Exception ex) when (ex is DecoderFallbackException or JsonException or InvalidDataException)
                {
                    result._findings.Add(
                        Blocked(
                            id,
                            "conflict",
                            $"Settings.json for '{settingsId}' is invalid or conflicts with the layout mapping for '{id}'. Reconcile the files and rerun the upgrade.",
                            UpgradeEvidence.InApp($"ui/{settingsId}/Settings.json", 0, "defaultDataType")
                        )
                    );
                }
            }
        }
        return result;
    }

    private static UpgradeFinding? CheckMapping(
        LayoutSetMigrationPlan plan,
        string id,
        string? taskType,
        IReadOnlySet<string>? dataTypes,
        bool metadataExists
    )
    {
        var required = !plan.IsSubform && taskType is "data" or "payment" or "signing";
        if (string.IsNullOrWhiteSpace(plan.DataType))
        {
            // A receipt, subform or service task is not a data-entry task. An unknown
            // mapping still needs review before we discard the only record of it.
            if (plan.IsSubform || (!required && (taskType is not null || plan.Type == "receipt")))
                return null;

            return Blocked(
                id,
                "missing",
                $"Layout set '{plan.SourceId}' had no dataType in layout-sets.json. Connect a data model to '{id}' and rerun the upgrade."
            );
        }

        if (dataTypes is null)
        {
            // Standalone layout folders can also be migrated without an app or process.
            if (!metadataExists && !required)
                return null;

            return Blocked(
                id,
                "unavailable",
                $"Cannot check the data type mapped to '{id}'. Restore a valid applicationmetadata.json and rerun the upgrade.",
                UpgradeEvidence.InApp(Metadata, 0, "dataTypes")
            );
        }

        return dataTypes.Contains(plan.DataType)
            ? null
            : Blocked(
                id,
                "notFound",
                $"The data type mapped to '{id}' is not declared in applicationmetadata.json. Correct the mapping and rerun the upgrade.",
                UpgradeEvidence.InApp(Metadata, 0, "dataTypes")
            );
    }

    public static UpgradeFinding Blocked(
        string id,
        string reason,
        string guidance,
        params UpgradeEvidence[] evidence
    ) =>
        new(
            $"task.defaultDataType.{reason}",
            "Task settings",
            reason == "ambiguous" ? "resolveLayoutMapping" : "connectDataModel",
            id,
            "manual",
            reason == "ambiguous" ? $"Resolve the layout mapping for {id}" : $"Connect a data model to {id}",
            guidance,
            [UpgradeEvidence.InApp("ui/layout-sets.json", 0, id), .. evidence]
        );

    private static byte[]? ReadSettings(string folder)
    {
        var path = Path.Combine(folder, TaskUiSettings.SettingsFileName);
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    public void Apply(string id, string folder)
    {
        if (!_settings.TryGetValue(id, out var edit))
            return;

        var current = ReadSettings(folder);
        if (edit.Proposed.AsSpan().SequenceEqual(current))
            return;

        if ((current is null) != (edit.Expected is null) || !current.AsSpan().SequenceEqual(edit.Expected))
            throw new IOException($"The UI settings for '{id}' changed during migration.");

        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, TaskUiSettings.SettingsFileName), edit.Proposed);
        if (!edit.Proposed.AsSpan().SequenceEqual(ReadSettings(folder)))
            throw new IOException($"Could not verify the migrated UI settings for '{id}'.");
    }

    // Insert only the missing fields at the root object. The rest, including comments, trailing
    // commas, line endings and the UTF-8 BOM, stays byte-for-byte intact.
    private static byte[]? SetDefaultDataType(byte[]? current, string? dataType, string? type)
    {
        var bytes = current ?? "{\n}"u8.ToArray();
        var (text, bom) = Utf8TextFile.Decode(bytes);
        var settings = ParseObject(text);
        var additions = new List<string>();
        Add("defaultDataType", dataType);
        Add("type", type);
        if (additions.Count == 0)
            return current;

        var prefix = bom ? 3 : 0;
        var reader = new Utf8JsonReader(
            bytes.AsSpan(prefix),
            new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip }
        );
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException();
        var offset = prefix + (int)reader.BytesConsumed;
        var indent = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n  " : "\n  ";
        var comma = settings.Count == additions.Count ? "" : ",";
        var insert = Encoding.UTF8.GetBytes(indent + string.Join("," + indent, additions) + comma);
        byte[] proposed = [.. bytes.AsSpan(0, offset), .. insert, .. bytes.AsSpan(offset)];
        if (!JsonNode.DeepEquals(settings, ParseObject(Utf8TextFile.Decode(proposed).Text)))
            throw new InvalidDataException();
        return proposed;

        void Add(string name, string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return;
            if (settings.TryGetPropertyValue(name, out var existing))
            {
                if (!JsonNode.DeepEquals(existing, JsonValue.Create(value)))
                    throw new InvalidDataException();
                return;
            }
            settings[name] = value;
            additions.Add($"\"{name}\": {JsonSerializer.Serialize(value)}");
        }
    }

    private static JsonObject ParseObject(string text) =>
        JsonNode.Parse(text, documentOptions: TaskUiSettings.JsonOptions with { AllowDuplicateProperties = false })
            as JsonObject
        ?? throw new JsonException();

    private static HashSet<string>? ReadDataTypes(string path)
    {
        try
        {
            using var metadata = JsonDocument.Parse(File.ReadAllText(path), TaskUiSettings.JsonOptions);
            var dataTypes = Property(metadata.RootElement, "dataTypes");
            if (dataTypes.ValueKind != JsonValueKind.Array)
                return null;

            return dataTypes
                .EnumerateArray()
                .Select(node => Property(node, "id"))
                .Where(value => value.ValueKind == JsonValueKind.String)
                .Select(value => value.GetString())
                .OfType<string>()
                .ToHashSet(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return null;
        }

        // The app reads metadata properties case-insensitively, with the last occurrence winning.
        static JsonElement Property(JsonElement node, string name) =>
            node.ValueKind == JsonValueKind.Object
                ? node.EnumerateObject()
                    .LastOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    .Value
                : default;
    }

    private static Dictionary<string, string> ReadTaskTypes(string projectFolder)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (AppFiles.Resolve(projectFolder, Process) is not { } path)
            return result;
        XNamespace altinn = "http://altinn.no/process";
        try
        {
            var process = XDocument.Load(path).Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "process");
            foreach (var task in process?.Elements() ?? [])
            {
                if (
                    task.Attribute("id")?.Value is { } id
                    && task.Element(task.Name.Namespace + "extensionElements")
                        ?.Element(altinn + "taskExtension")
                        ?.Element(altinn + "taskType")
                        ?.Value
                        is { } type
                )
                    result[id] = type.Trim().ToLowerInvariant();
            }
        }
        catch (XmlException)
        {
            // A missing task type cannot establish that a mapping is optional.
        }
        return result;
    }
}
