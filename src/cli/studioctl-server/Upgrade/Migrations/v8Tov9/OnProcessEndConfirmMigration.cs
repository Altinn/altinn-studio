using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Sets <c>"onProcessEnd": { "confirm": true }</c> in applicationmetadata.json for an app that confirmed its instances
/// as complete in v8, where the eFormidling task confirmed once the shipment was delivered and the Fiks Arkiv task
/// confirmed after the archive's receipt when <c>SuccessHandling:MarkInstanceComplete</c> was on (off by default). The
/// v9 tasks never confirm; only this setting does, once the process has ended. The file is edited in place, keeping its
/// encoding, line endings and indentation.
/// </summary>
internal static class OnProcessEndConfirmMigration
{
    private const string PropertyName = "onProcessEnd";
    private const string ConfirmName = "confirm";
    private static readonly XNamespace _altinnNs = FormsProcess.AltinnNamespace;

    private static readonly JsonDocumentOptions _settingsOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public static async Task<MigrationResult> Plan(string projectFolder)
    {
        var builder = new MigrationResultBuilder();
        var file = AppPaths.ProjectRelative(AppPaths.Metadata);
        var origin = ConfirmationTasks(projectFolder, builder);
        if (origin is not var (reason, evidence))
        {
            // A rerun finds no reason once the Fiks Arkiv step has removed MarkInstanceComplete.
            if (await AlreadyConfirms(projectFolder))
            {
                builder.Findings.Add(
                    UpgradeFinding.Checked(
                        "process.alreadyConfirms",
                        $"{file} already sets onProcessEnd.confirm, so the app keeps confirming instances.",
                        [new(AppPaths.Metadata, 0, "onProcessEnd.confirm")]
                    )
                );
            }
            return builder.Build();
        }

        var metadataFile = UpgradeApp.Find(projectFolder, AppPaths.Metadata);
        if (metadataFile is null)
        {
            builder.Findings.Add(
                UpgradeFinding.Manual(
                    "process.missingConfirmationMetadata",
                    $"Could not find {file}; add \"onProcessEnd\": {{ \"confirm\": true }} to it: {reason}.",
                    evidence
                )
            );
            return builder.Build();
        }

        if (!AppFileText.TryDecode(await File.ReadAllBytesAsync(metadataFile), out var text, out var hadBom))
            return Unreadable("invalid UTF-8");

        byte[] json;
        MetadataObject? root;
        try
        {
            json = Encoding.UTF8.GetBytes(text);
            root = ReadRoot(json, out var error);
            if (root is null)
                return Unreadable(error);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return Unreadable(ex.Message);
        }

        byte[] edited;
        var onProcessEnd = root.Find(PropertyName);
        if (onProcessEnd is null)
        {
            edited = AddProperty(json, root, $"\"{PropertyName}\": {{ \"{ConfirmName}\": true }}");
        }
        else if (onProcessEnd.Object is not { } settings)
        {
            builder.Findings.Add(
                UpgradeFinding.Manual(
                    "process.invalidEndSettings",
                    $"{file} has an onProcessEnd that is not an object ({Raw(json, onProcessEnd)}). Left it as it "
                        + $"is; make it {{ \"confirm\": true }}: {reason}.",
                    evidence
                )
            );
            return builder.Build();
        }
        else if (settings.Find(ConfirmName) is { } confirm)
        {
            // Only someone who has already upgraded the app writes onProcessEnd, so this is their choice.
            builder.Findings.Add(
                confirm.Kind == JsonTokenType.True
                    ? UpgradeFinding.Checked(
                        "process.alreadyConfirms",
                        $"{file} already sets onProcessEnd.confirm, so the app keeps confirming instances: {reason}.",
                        evidence
                    )
                    : UpgradeFinding.Warning(
                        "process.keptConfirmation",
                        $"{file} sets onProcessEnd.confirm to {Raw(json, confirm)}, so the v9 app does not "
                            + $"confirm instances as complete, while {reason}. Left it as it is; set it to true if the "
                            + "service owner relies on the confirmation.",
                        evidence
                    )
            );
            return builder.Build();
        }
        else
        {
            edited = AddProperty(json, settings, $"\"{ConfirmName}\": true");
        }

        builder.Edits.Add(AppFile.ReplaceText(metadataFile, text, Encoding.UTF8.GetString(edited), hadBom));
        builder.Findings.Add(
            UpgradeFinding.Changed(
                "process.enabledConfirmation",
                $"Set onProcessEnd.confirm in {file}: {reason}. The v9 tasks do not confirm, so the app confirms "
                    + "the instance as complete when the process ends instead.",
                evidence
            )
        );
        return builder.Build();

        MigrationResult Unreadable(string diagnostic)
        {
            builder.Findings.Add(
                UpgradeFinding.Manual(
                    "process.unreadableConfirmationMetadata",
                    $"Could not read {file} ({diagnostic}); add \"onProcessEnd\": {{ \"confirm\": true }} to it "
                        + $"manually: {reason}.",
                    evidence
                )
            );
            return builder.Build();
        }
    }

    private static async Task<bool> AlreadyConfirms(string projectFolder)
    {
        var metadataFile = UpgradeApp.Find(projectFolder, AppPaths.Metadata);
        if (
            metadataFile is null
            || !AppFileText.TryDecode(await File.ReadAllBytesAsync(metadataFile), out var text, out _)
        )
            return false;
        try
        {
            var root = ReadRoot(Encoding.UTF8.GetBytes(text), out _);
            return root?.Find(PropertyName)?.Object?.Find(ConfirmName)?.Kind == JsonTokenType.True;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>The tasks and settings that confirmed instances in v8.</summary>
    private static (string Reason, UpgradeEvidence[] Evidence)? ConfirmationTasks(
        string projectFolder,
        MigrationResultBuilder builder
    )
    {
        var processFile = UpgradeApp.Find(projectFolder, AppPaths.Process);
        if (processFile is null)
            return null;

        static void ReportUnreadableProcess(MigrationResultBuilder resultBuilder, string reason) =>
            resultBuilder.Findings.Add(
                UpgradeFinding.Warning(
                    "process.unreadableConfirmationTasks",
                    $"Could not parse {AppPaths.ProjectRelative(AppPaths.Process)} ({reason}); skipped checking whether the app "
                        + "confirmed instances in v8.",
                    [new UpgradeEvidence(AppPaths.Process)]
                )
            );

        if (!AppFileText.TryDecode(File.ReadAllBytes(processFile), out var processText, out _))
        {
            ReportUnreadableProcess(builder, "invalid UTF-8");
            return null;
        }

        XDocument doc;
        try
        {
            doc = XDocument.Parse(processText);
        }
        catch (XmlException ex)
        {
            ReportUnreadableProcess(builder, ex.Message);
            return null;
        }

        var eFormidlingTasks = TasksOfType(doc, "eFormidling");
        List<string> fiksArkivTasks = [.. TasksOfType(doc, "fiksArkiv").Select(t => t.Id)];
        List<string> sending = [.. eFormidlingTasks.Where(t => !IsDisabledEverywhere(t.Task)).Select(t => t.Id)];
        if (fiksArkivTasks.Count > 0)
        {
            var (on, off) = ReadMarkInstanceComplete(projectFolder);
            if (on.Count > 0)
            {
                // Where appsettings.json leaves it unset, v8's default (off) applied to every other environment.
                var defaultOff =
                    !on.Contains(AppPaths.AppSettingsFileName) && !off.Contains(AppPaths.AppSettingsFileName);
                if (defaultOff || off.Count > 0)
                {
                    var affected = defaultOff ? off.Prepend(AppPaths.AppSettingsFileName) : off;
                    var offFiles = string.Join(
                        ", ",
                        defaultOff ? off.Prepend($"{AppPaths.AppSettingsFileName} (not set, off by default)") : off
                    );
                    builder.Findings.Add(
                        UpgradeFinding.Warning(
                            "process.confirmationOverrides",
                            $"MarkInstanceComplete was off in {offFiles}, so the Fiks Arkiv task did not "
                                + "confirm instances in those environments. onProcessEnd.confirm applies in every "
                                + "environment.",
                            [
                                .. affected.Select(file =>
                                    UpgradeEvidence.InApp(file, 0, "SuccessHandling:MarkInstanceComplete")
                                ),
                            ]
                        )
                    );
                }
                return DescribeOrigin(sending, fiksArkivTasks, on);
            }
        }

        if (sending.Count > 0)
            return DescribeOrigin(sending, [], []);
        if (eFormidlingTasks.Count > 0)
        {
            var file = AppPaths.ProjectRelative(AppPaths.Metadata);
            builder.Findings.Add(
                UpgradeFinding.Warning(
                    "process.deliveryDisabled",
                    $"The eFormidling task(s) {string.Join(", ", eFormidlingTasks.Select(t => $"'{t.Id}'"))} are disabled in every environment, so in v8 they sent nothing and "
                        + "confirmed nothing, and onProcessEnd.confirm was not set. When you enable one, also set "
                        + $"\"onProcessEnd\": {{ \"confirm\": true }} in {file} to confirm instances as complete, "
                        + "as v8 did once a shipment was delivered.",
                    [.. eFormidlingTasks.Select(t => new UpgradeEvidence(AppPaths.Process, 0, t.Id))]
                )
            );
        }
        return null;
    }

    private static (string Reason, UpgradeEvidence[] Evidence) DescribeOrigin(
        IReadOnlyList<string> eFormidlingTasks,
        IReadOnlyList<string> fiksArkivTasks,
        IReadOnlyList<string> settingsFiles
    )
    {
        var shipments = eFormidlingTasks.Select(id =>
            $"the eFormidling task '{id}' confirmed the instance as complete once the shipment was delivered"
        );
        var archives = fiksArkivTasks.Select(id =>
            $"the Fiks Arkiv task '{id}' confirmed the instance as complete once the archive confirmed "
            + $"the record, with MarkInstanceComplete on in {string.Join(", ", settingsFiles)}"
        );
        var reason = $"in v8 {string.Join("; and ", shipments.Concat(archives))}";
        UpgradeEvidence[] evidence =
        [
            new(AppPaths.Metadata, 0, "onProcessEnd.confirm"),
            .. eFormidlingTasks.Select(id => new UpgradeEvidence(AppPaths.Process, 0, id)),
            .. fiksArkivTasks.Select(id => new UpgradeEvidence(AppPaths.Process, 0, id)),
            .. settingsFiles.Select(file => UpgradeEvidence.InApp(file, 0, "SuccessHandling:MarkInstanceComplete")),
        ];
        return (reason, evidence);
    }

    /// <summary>
    /// The tasks of every process in <paramref name="process"/> whose <c>altinn:taskType</c> is
    /// <paramref name="taskType"/>, ignoring case.
    /// </summary>
    internal static List<(string Id, XElement Task)> TasksOfType(XDocument process, string taskType)
    {
        List<(string Id, XElement Task)> tasks = [];
        foreach (
            var task in process.Root?.Elements().Where(e => e.Name.LocalName == "process").SelectMany(p => p.Elements())
                ?? []
        )
        {
            var extension = task.Elements()
                .FirstOrDefault(e => e.Name.LocalName == "extensionElements")
                ?.Element(_altinnNs + "taskExtension");
            if (extension is null || task.Attribute("id")?.Value is not { } taskId)
                continue;

            var type = extension.Element(_altinnNs + "taskType")?.Value.Trim();
            if (string.Equals(type, taskType, StringComparison.OrdinalIgnoreCase))
                tasks.Add((taskId, task));
        }
        return tasks;
    }

    /// <summary>
    /// Whether <c>&lt;altinn:disabled&gt;</c> turns the eFormidling task off in every environment: the element without
    /// an environment says true, and no environment-specific one says otherwise. A value that is not a boolean
    /// counts as on.
    /// </summary>
    internal static bool IsDisabledEverywhere(XElement task)
    {
        var disabled = task.Descendants(_altinnNs + "disabled").ToList();
        bool IsTrue(XElement element) => bool.TryParse(element.Value.Trim(), out var value) && value;
        bool HasEnvironment(XElement element) => !string.IsNullOrWhiteSpace(element.Attribute("env")?.Value);

        return disabled.Exists(element => !HasEnvironment(element) && IsTrue(element))
            && disabled.Where(HasEnvironment).All(IsTrue);
    }

    /// <summary>
    /// The appsettings files that set <c>SuccessHandling:MarkInstanceComplete</c> on and off. Keys are matched ignoring
    /// case and values may be strings, as the configuration binder reads them.
    /// </summary>
    private static (List<string> On, List<string> Off) ReadMarkInstanceComplete(string projectFolder)
    {
        var appFolder = Path.Combine(projectFolder, AppPaths.App);

        var on = new List<string>();
        var off = new List<string>();
        if (!Directory.Exists(appFolder))
            return (on, off);
        foreach (
            var file in Directory
                .EnumerateFiles(appFolder, AppPaths.AppSettingsFilePattern)
                .Order(StringComparer.Ordinal)
        )
        {
            if (!AppFileText.TryDecode(File.ReadAllBytes(file), out var settingsText, out _))
                continue;

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(settingsText, _settingsOptions);
            }
            catch (JsonException)
            {
                continue;
            }

            using (doc)
            {
                var flags = MarkInstanceCompleteValues(doc.RootElement).ToList();
                if (flags.Contains(true))
                    on.Add(Path.GetFileName(file));
                else if (flags.Contains(false))
                    off.Add(Path.GetFileName(file));
            }
        }

        return (on, off);
    }

    /// <summary>
    /// The <c>MarkInstanceComplete</c> values in every <c>SuccessHandling</c> object, the objects the Fiks Arkiv
    /// settings step removes it from. An app can bind the Fiks Arkiv settings from a section of any name.
    /// </summary>
    private static IEnumerable<bool> MarkInstanceCompleteValues(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
            return element.EnumerateArray().SelectMany(MarkInstanceCompleteValues);
        if (element.ValueKind != JsonValueKind.Object)
            return [];

        var values = new List<bool>();
        foreach (var property in element.EnumerateObject())
        {
            if (
                property.Name.Equals("SuccessHandling", StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.Object
            )
            {
                values.AddRange(
                    property
                        .Value.EnumerateObject()
                        .Where(setting =>
                            setting.Name.Equals("MarkInstanceComplete", StringComparison.OrdinalIgnoreCase)
                        )
                        .Select(setting => AsBool(setting.Value))
                        .OfType<bool>()
                );
            }
            values.AddRange(MarkInstanceCompleteValues(property.Value));
        }
        return values;
    }

    private static bool? AsBool(JsonElement value) =>
        value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String when bool.TryParse(value.GetString(), out var parsed) => parsed,
            _ => null,
        };

    /// <summary>
    /// Adds <paramref name="property"/> after the object's last property, on a line of its own indented like the first
    /// property when that one starts its line, otherwise on the same line. An empty object gets it inline.
    /// </summary>
    private static byte[] AddProperty(byte[] json, MetadataObject target, string property)
    {
        if (target.FirstPropertyStart is not { } first || target.LastValueEnd is not { } last)
            return Splice(json, target.Start, target.End + 1, $"{{ {property} }}");

        var newline = json.AsSpan().IndexOf("\r\n"u8) >= 0 ? "\r\n" : "\n";
        var insertion = LineIndent(json, first) is { } indent ? $",{newline}{indent}{property}" : $", {property}";
        return Splice(json, last, last, insertion);
    }

    /// <summary>The whitespace before <paramref name="position"/> on its line, or null when anything else is there.</summary>
    private static string? LineIndent(byte[] json, int position)
    {
        var start = position;
        while (start > 0 && json[start - 1] is (byte)' ' or (byte)'\t')
            start--;
        return start == 0 || json[start - 1] == (byte)'\n'
            ? Encoding.UTF8.GetString(json, start, position - start)
            : null;
    }

    private static byte[] Splice(byte[] json, int start, int end, string replacement) =>
        [.. json.AsSpan(0, start), .. Encoding.UTF8.GetBytes(replacement), .. json.AsSpan(end)];

    private static string Raw(byte[] json, MetadataProperty property) =>
        Encoding.UTF8.GetString(json, property.ValueStart, property.ValueEnd - property.ValueStart);

    /// <summary>Reads the root object, and the <c>onProcessEnd</c> object in it.</summary>
    private static MetadataObject? ReadRoot(byte[] json, out string error)
    {
        var reader = new Utf8JsonReader(json, AppJsonOptions.Reader);
        error = "The root is not an object.";
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            return null;
        var root = ReadObject(ref reader, descend: true);
        error = "The file has content after the root object.";
        return reader.Read() ? null : root;
    }

    /// <summary>Reads the object the reader is on, leaving the reader on its end.</summary>
    private static MetadataObject ReadObject(ref Utf8JsonReader reader, bool descend)
    {
        var layout = new MetadataObject((int)reader.TokenStartIndex);
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var name = reader.GetString() ?? "";
            layout.FirstPropertyStart ??= (int)reader.TokenStartIndex;
            reader.Read();
            var valueStart = (int)reader.TokenStartIndex;
            var kind = reader.TokenType;
            MetadataObject? nested = null;
            if (descend && kind == JsonTokenType.StartObject && IsProperty(name, PropertyName))
                nested = ReadObject(ref reader, descend: false);
            else
                reader.Skip();
            var valueEnd = (int)reader.BytesConsumed;
            layout.Properties.Add(new MetadataProperty(name, kind, valueStart, valueEnd, nested));
            layout.LastValueEnd = valueEnd;
        }
        layout.End = (int)reader.TokenStartIndex;
        return layout;
    }

    // The app matches the property names in applicationmetadata.json ignoring case.
    private static bool IsProperty(string? name, string expected) =>
        string.Equals(name, expected, StringComparison.OrdinalIgnoreCase);

    private sealed record MetadataProperty(
        string Name,
        JsonTokenType Kind,
        int ValueStart,
        int ValueEnd,
        MetadataObject? Object
    );

    private sealed class MetadataObject(int start)
    {
        public int Start { get; } = start;
        public int End { get; set; }
        public int? FirstPropertyStart { get; set; }
        public int? LastValueEnd { get; set; }
        public List<MetadataProperty> Properties { get; } = [];

        public MetadataProperty? Find(string name) => Properties.Find(property => IsProperty(property.Name, name));
    }
}
