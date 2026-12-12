using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Altinn.Studio.Common.Domain;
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
        var origin = ConfirmationTasks(projectFolder, builder);
        if (origin is null)
        {
            // A rerun finds no reason once the Fiks Arkiv step has removed MarkInstanceComplete.
            if (await AlreadyConfirms(projectFolder))
                builder.Findings.Add(
                    UpgradeFinding.Checked(
                        "process.alreadyConfirms",
                        evidence: [new(AppPaths.Metadata, 0, "onProcessEnd.confirm")]
                    )
                );
            return builder.Build();
        }

        var evidence = origin.Evidence();
        var metadataFile = AppFiles.Find(projectFolder, AppPaths.Metadata);
        if (metadataFile is null)
        {
            builder.Findings.Add(
                UpgradeFinding.Manual("process.missingConfirmationMetadata", origin, evidence: evidence)
            );
            return builder.Build();
        }

        bool hadBom;
        string text;
        byte[] json;
        MetadataObject? root;
        try
        {
            (text, hadBom) = Utf8TextFile.Decode(await File.ReadAllBytesAsync(metadataFile));
            json = Encoding.UTF8.GetBytes(text);
            root = ReadRoot(json, out var error);
            if (root is null)
                return Unreadable(new ProcessReadFailure(error));
        }
        catch (Exception ex) when (ex is DecoderFallbackException or JsonException or InvalidOperationException)
        {
            return Unreadable(ProcessReadFailure.From(ex));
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
                    new ConfirmationSetting(origin, Raw(json, onProcessEnd)),
                    evidence: evidence
                )
            );
            return builder.Build();
        }
        else if (settings.Find(ConfirmName) is { } confirm)
        {
            // Only someone who has already upgraded the app writes onProcessEnd, so this is their choice.
            builder.Findings.Add(
                confirm.Kind == JsonTokenType.True
                    ? UpgradeFinding.Checked("process.alreadyConfirms", origin, evidence: evidence)
                    : UpgradeFinding.Review(
                        "process.keptConfirmation",
                        new ConfirmationSetting(origin, Raw(json, confirm)),
                        evidence: evidence
                    )
            );
            return builder.Build();
        }
        else
        {
            edited = AddProperty(json, settings, $"\"{ConfirmName}\": true");
        }

        builder.Edits.Add(Utf8TextFile.ReplaceText(metadataFile, text, Encoding.UTF8.GetString(edited), hadBom));
        builder.Findings.Add(UpgradeFinding.Changed("process.enabledConfirmation", origin, evidence: evidence));
        return builder.Build();

        MigrationResult Unreadable(ProcessReadFailure failure)
        {
            builder.Findings.Add(
                UpgradeFinding.Manual(
                    "process.unreadableConfirmationMetadata",
                    new ConfirmationReadFailure(origin, failure),
                    evidence: evidence
                )
            );
            return builder.Build();
        }
    }

    private static async Task<bool> AlreadyConfirms(string projectFolder)
    {
        var metadataFile = AppFiles.Find(projectFolder, AppPaths.Metadata);
        if (metadataFile is null)
            return false;
        try
        {
            var (text, _) = Utf8TextFile.Decode(await File.ReadAllBytesAsync(metadataFile));
            var root = ReadRoot(Encoding.UTF8.GetBytes(text), out _);
            return root?.Find(PropertyName)?.Object?.Find(ConfirmName)?.Kind == JsonTokenType.True;
        }
        catch (Exception ex) when (ex is DecoderFallbackException or JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>The tasks and settings that confirmed instances in v8.</summary>
    private static ProcessConfirmation? ConfirmationTasks(string projectFolder, MigrationResultBuilder builder)
    {
        var processFile = AppFiles.Find(projectFolder, AppPaths.Process);
        if (processFile is null)
            return null;

        XDocument doc;
        try
        {
            doc = XDocument.Parse(Utf8TextFile.Decode(File.ReadAllBytes(processFile)).Text);
        }
        catch (Exception ex) when (ex is XmlException or DecoderFallbackException)
        {
            builder.Findings.Add(
                UpgradeFinding.Review(
                    "process.unreadableConfirmationTasks",
                    ProcessReadFailure.From(ex),
                    evidence: [ProcessEvidence.Document]
                )
            );
            return null;
        }

        var eFormidlingTasks = new List<(string Id, XElement Task)>();
        var fiksArkivTasks = new List<string>();
        foreach (
            var task in doc.Root?.Elements().Where(e => e.Name.LocalName == "process").SelectMany(p => p.Elements())
                ?? []
        )
        {
            var extension = task.Elements()
                .FirstOrDefault(e => e.Name.LocalName == "extensionElements")
                ?.Element(_altinnNs + "taskExtension");
            var taskType = extension?.Element(_altinnNs + "taskType")?.Value.Trim();
            if (extension is null || task.Attribute("id")?.Value is not { } taskId)
                continue;

            if (string.Equals(taskType, "eFormidling", StringComparison.OrdinalIgnoreCase))
                eFormidlingTasks.Add((taskId, task));
            else if (string.Equals(taskType, "fiksArkiv", StringComparison.OrdinalIgnoreCase))
                fiksArkivTasks.Add(taskId);
        }

        ValueList<string> sending = [.. eFormidlingTasks.Where(t => !IsDisabledEverywhere(t.Task)).Select(t => t.Id)];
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
                    builder.Findings.Add(
                        UpgradeFinding.Review(
                            "process.confirmationOverrides",
                            new ConfirmationOverrides(defaultOff, [.. off]),
                            evidence:
                            [
                                .. affected.Select(file =>
                                    UpgradeEvidence.InApp(file, 0, "SuccessHandling:MarkInstanceComplete")
                                ),
                            ]
                        )
                    );
                }
                return new ProcessConfirmation(sending, [.. fiksArkivTasks], [.. on]);
            }
        }

        if (sending.Count > 0)
            return new ProcessConfirmation(sending, [], []);
        if (eFormidlingTasks.Count > 0)
        {
            builder.Findings.Add(
                UpgradeFinding.Review(
                    "process.deliveryDisabled",
                    evidence: [.. eFormidlingTasks.Select(t => ProcessEvidence.Task(t.Id, "eFormidling"))]
                )
            );
        }
        return null;
    }

    /// <summary>
    /// Whether <c>&lt;altinn:disabled&gt;</c> turns the eFormidling task off in every environment: the element without
    /// an environment says true, and no environment-specific one says otherwise.
    /// </summary>
    private static bool IsDisabledEverywhere(XElement task)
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
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(Utf8TextFile.Decode(File.ReadAllBytes(file)).Text, _settingsOptions);
            }
            catch (Exception ex) when (ex is JsonException or DecoderFallbackException)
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
    private static MetadataObject? ReadRoot(byte[] json, out ProcessReadError error)
    {
        var reader = new Utf8JsonReader(json, AppFileJson.Reader);
        error = ProcessReadError.NotAnObject;
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            return null;
        var root = ReadObject(ref reader, descend: true);
        error = ProcessReadError.TrailingContent;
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
