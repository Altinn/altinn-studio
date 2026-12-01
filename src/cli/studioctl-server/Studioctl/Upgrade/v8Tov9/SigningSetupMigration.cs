using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade.v8Tov9.PolicyMigration;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Gives the data types that a signing task keeps its signatures and signee states in the settings the v9 build
/// requires of them, and reports a signing task that requires no signature:
/// <list type="bullet">
/// <item>
/// <c>allowedContributors</c> of exactly <c>["app:owned"]</c>, which leaves writing them to the app (ALTINNAPP1016).
/// </item>
/// <item>
/// <c>actionRequiredToRead</c> and <c>actionRequiredToWrite</c>, which keep the data to the app when the policy
/// grants the action to the service owner only (ALTINNAPP1032). The app reads and writes such a data type as the
/// service owner, so the policy is made to grant the service owner every action these data types name.
/// </item>
/// <item>
/// A to-do for a task in which neither the signing validator nor the <c>minCount</c> of the signature data type
/// requires a signature (ALTINNAPP1031). Requiring one makes the app reject instances it accepts today, which is
/// for the developer to decide.
/// </item>
/// </list>
///
/// The conditions are those of SigningTaskUtils and ProcessDataTypeUtils in Altinn.App.Analyzers, for every signing
/// task, whether or not an instance can reach it. Both files are read the way the app reads them: process.bpmn with
/// the first process, the task type matched exactly and the first occurrence of each single-valued element;
/// applicationmetadata.json with property names matched case-insensitively, the last of a duplicate property
/// winning, and the first data type with an id being the one used. A data type's tasks are read from
/// <c>taskIds</c> only, so this runs after <see cref="DataTypeTaskIdsMigration"/>, and after
/// <see cref="AllowedContributorsMigration"/>, so the contributors are set under the spelling it leaves.
/// applicationmetadata.json is edited in place, so its formatting and property order are kept.
/// </summary>
internal static class SigningSetupMigration
{
    private const string MetadataPath = "config/applicationmetadata.json";
    private const string ProcessPath = "config/process/process.bpmn";
    private const string AppOwned = "app:owned";
    private const string DefaultAction = "signature-access";
    private const string ContributorsName = "allowedContributors";
    private const string LegacyContributorsName = "allowedContributers";
    private const string ReadActionName = "actionRequiredToRead";
    private const string WriteActionName = "actionRequiredToWrite";

    private const string ManualCheck =
        "on the data types that each signing task names in signatureDataType and signeeStatesDataTypeId, set "
        + $"{ContributorsName} to [\"{AppOwned}\"], and {ReadActionName} and {WriteActionName} to an action that policy.xml "
        + "grants to the service owner only.";

    private const string WhyAppOwned =
        "v9 requires the data types a signing task keeps its signatures and signee states in to be app-owned, "
        + "which leaves writing them to the app.";

    private const string WhyActions =
        "v9 requires an action to read and to write the data types a signing task keeps its signatures and signee "
        + "states in, which keeps them to the app when policy.xml grants the action to the service owner only. The "
        + "app reads and writes them as the service owner.";

    private static readonly XNamespace _bpmnNs = "http://www.omg.org/spec/BPMN/20100524/MODEL";
    private static readonly XNamespace _altinnNs = "http://altinn.no/process";

    private static readonly JsonReaderOptions _readerOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static async Task<MigrationResult> Migrate(string projectFolder)
    {
        var messages = new List<UpgradeMessage>();

        var processFile = AppFiles.Resolve(projectFolder, ProcessPath);
        var metadataFile = AppFiles.Resolve(projectFolder, MetadataPath);
        if (processFile is null || metadataFile is null)
            return new MigrationResult(messages);

        List<SigningTask> tasks;
        try
        {
            tasks = ReadSigningTasks(await File.ReadAllBytesAsync(processFile));
        }
        catch (Exception ex) when (ex is DecoderFallbackException or XmlException)
        {
            messages.Todo($"Could not read {ProcessPath} ({ex.Message}); if the app has a signing task, {ManualCheck}");
            return new MigrationResult(messages);
        }

        if (tasks.Count == 0)
            return new MigrationResult(messages);

        byte[] json;
        bool hadBom;
        List<DataType> dataTypes;
        try
        {
            var decoded = Utf8TextFile.Decode(await File.ReadAllBytesAsync(metadataFile));
            json = Encoding.UTF8.GetBytes(decoded.Text);
            hadBom = decoded.HadBom;
            dataTypes = ReadDataTypes(json);
        }
        catch (Exception ex) when (ex is DecoderFallbackException or JsonException)
        {
            messages.Todo($"Could not read {MetadataPath} ({ex.Message}); {ManualCheck}");
            return new MigrationResult(messages);
        }

        var signingDataTypes = tasks
            .SelectMany(task => new[] { task.SignatureDataType, task.SigneeStatesDataType })
            .OfType<string>()
            .Select(id => dataTypes.Find(dataType => dataType.Id == id))
            .OfType<DataType>()
            .Distinct()
            .ToList();

        var edits = new List<Edit>();
        var changes = new List<Change>();
        foreach (var dataType in signingDataTypes)
            Plan(json, dataType, edits, changes);

        if (edits.Count > 0)
            await Utf8TextFile.Write(metadataFile, Apply(json, edits), hadBom);

        // The contributors before the actions, whichever data type comes first.
        var reported = changes
            .GroupBy(change => (change.Properties, change.Value, change.Why))
            .OrderBy(change => change.Key.Why == WhyActions);
        foreach (var change in reported)
        {
            messages.Warn(
                $"Set {change.Key.Properties} to {change.Key.Value} on data type(s) "
                    + $"{string.Join(", ", change.Select(c => $"'{c.DataTypeId}'"))} in {MetadataPath}. {change.Key.Why}"
            );
        }

        var requiredActions = signingDataTypes
            .SelectMany(dataType => new[] { dataType.ReadAction?.Action, dataType.WriteAction?.Action })
            .Select(action => action ?? DefaultAction)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (requiredActions.Count > 0)
        {
            var policy = await new ServiceOwnerPolicyMigrator(projectFolder).GrantSigningDataActions(requiredActions);
            messages.AddRange(policy.Messages);
        }

        foreach (var task in tasks)
        {
            if (FindUnenforced(task, dataTypes) is { } unenforced)
            {
                messages.Todo(
                    $"Nothing in the configuration of signing task '{task.Id}' requires a signature: "
                        + $"{unenforced.Reason}. {unenforced.Fix}, unless a validator of the app's own requires the "
                        + "signatures. The upgrade leaves this to you, since the app then rejects instances it "
                        + "accepts today."
                );
            }
        }

        return new MigrationResult(messages);
    }

    /// <summary>
    /// Adds the edits that make <paramref name="dataType"/> app-owned and require an action to read and to write,
    /// with what they change. A setting the data type already has is left as written.
    /// </summary>
    private static void Plan(byte[] json, DataType dataType, List<Edit> edits, List<Change> changes)
    {
        var id = dataType.Id ?? "<unknown>";
        var added = new List<(string Name, string Value)>();
        var appOwned = $"[\"{AppOwned}\"]";
        var defaultAction = $"\"{DefaultAction}\"";

        if (!IsAppOwned(dataType.EffectiveContributors))
        {
            var set = new List<string>();
            var legacyApplies = dataType.LegacyContributors is { Strings.Count: > 0 };
            if (legacyApplies && dataType.LegacyContributors is { } legacy)
            {
                edits.Add(ReplaceList(json, legacy));
                set.Add(LegacyContributorsName);
            }

            if (dataType.Contributors is { } contributors)
            {
                if (!IsAppOwned(contributors.Strings))
                {
                    edits.Add(ReplaceList(json, contributors));
                    set.Add(ContributorsName);
                }
            }
            else if (!legacyApplies)
            {
                added.Add((ContributorsName, appOwned));
                set.Add(ContributorsName);
            }

            changes.Add(new Change(id, string.Join(" and ", set), appOwned, WhyAppOwned));
        }

        var actionsSet = new List<string>();
        foreach (
            var (name, property) in new[]
            {
                (ReadActionName, dataType.ReadAction),
                (WriteActionName, dataType.WriteAction),
            }
        )
        {
            if (property is { Action: not null })
                continue;

            if (property is null)
                added.Add((name, defaultAction));
            else
                edits.Add(new Edit(property.ValueStart, property.ValueEnd, defaultAction));
            actionsSet.Add(name);
        }

        if (actionsSet.Count > 0)
            changes.Add(new Change(id, string.Join(" and ", actionsSet), defaultAction, WhyActions));

        if (added.Count > 0 && dataType.Last is { } last)
            edits.Add(Append(json, last, added));
    }

    /// <summary>
    /// Why nothing requires a signature in the task and what would, or null when something does. The signing
    /// validator runs only with <c>runDefaultValidator</c>, and requires the <c>minCount</c> of the signature data
    /// type and a signature from every signee of a signee provider; apart from it, a data type's <c>minCount</c>
    /// applies only in the tasks its <c>taskIds</c> lists. A configuration the app cannot read is left to the build
    /// checks that report it.
    /// </summary>
    private static (string Reason, string Fix)? FindUnenforced(SigningTask task, List<DataType> dataTypes)
    {
        if (
            task.SignatureDataType is not { } signatureDataTypeId
            || dataTypes.Find(dataType => dataType.Id == signatureDataTypeId) is not { MinCount: { } minCount }
            || task.RunDefaultValidator is not { } runDefaultValidator
        )
        {
            return null;
        }

        var minCountAppliesInTask = dataTypes.Exists(dataType =>
            dataType.Id == signatureDataTypeId && dataType.MinCount > 0 && dataType.TaskIds?.Contains(task.Id) is true
        );
        if (minCountAppliesInTask || (runDefaultValidator && (minCount > 0 || task.HasSignees)))
            return null;

        var signatures = $"the data type '{signatureDataTypeId}'";
        const string Setting = "<altinn:runDefaultValidator> in the task's <altinn:signatureConfig>";
        var setMinCount = $"minCount on {signatures} to the number of signatures the task needs";
        if (runDefaultValidator)
        {
            return (
                $"{signatures} has no minCount above 0, and the task has no signee provider whose signees must sign",
                $"Set {setMinCount}"
            );
        }

        if (minCount > 0)
        {
            return (
                $"{Setting} is not true, and the minCount of {signatures} applies only in a task that its taskIds lists",
                $"Set {Setting} to true"
            );
        }

        return (
            $"{Setting} is not true, and {signatures} has no minCount above 0",
            task.HasSignees
                ? $"Set {Setting} to true, which requires every signee to sign"
                : $"Set {Setting} to true, and {setMinCount}"
        );
    }

    /// <summary>
    /// The signing tasks that have a signature configuration, in document order: the <c>task</c> and
    /// <c>serviceTask</c> elements of the first process whose task type is exactly <c>signing</c>.
    /// </summary>
    private static List<SigningTask> ReadSigningTasks(byte[] bpmn)
    {
        // Strict decode, as the process rewriters do, and without the BOM XDocument.Parse rejects.
        var doc = XDocument.Parse(Utf8TextFile.Decode(bpmn).Text);
        var tasks = new List<SigningTask>();
        if (doc.Root is not { } definitions || definitions.Name != _bpmnNs + "definitions")
            return tasks;

        var process = definitions.Element(_bpmnNs + "process");
        var candidates =
            process?.Elements().Where(e => e.Name == _bpmnNs + "task" || e.Name == _bpmnNs + "serviceTask") ?? [];
        foreach (var task in candidates)
        {
            if (
                task.Attribute("id")?.Value is not { Length: > 0 } taskId
                || task.Element(_bpmnNs + "extensionElements")?.Element(_altinnNs + "taskExtension")
                    is not { } extension
                || extension.Element(_altinnNs + "taskType")?.Value != "signing"
                || extension.Element(_altinnNs + "signatureConfig") is not { } config
            )
            {
                continue;
            }

            var signeeStates = config.Element(_altinnNs + "signeeStatesDataTypeId");
            tasks.Add(
                new SigningTask(
                    taskId,
                    config.Element(_altinnNs + "signatureDataType")?.Value,
                    signeeStates?.Value,
                    ReadBoolean(config.Element(_altinnNs + "runDefaultValidator")),
                    // The app resolves signees only when both are set, and checks them for null only.
                    HasSignees: signeeStates is not null && config.Element(_altinnNs + "signeeProviderId") is not null
                )
            );
        }

        return tasks;
    }

    /// <summary>
    /// The element's value as the app reads a <c>bool</c>: false when the element is absent, and null when the app
    /// cannot read the value.
    /// </summary>
    private static bool? ReadBoolean(XElement? element)
    {
        if (element is null)
            return false;

        try
        {
            return XmlConvert.ToBoolean(element.Value);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Finds the objects in the root <c>dataTypes</c> array, each with what this migration reads of it and where
    /// in the file that is written.
    /// </summary>
    private static List<DataType> ReadDataTypes(byte[] json)
    {
        var reader = new Utf8JsonReader(json, _readerOptions);
        var dataTypes = new List<DataType>();
        string? rootProperty = null;
        var inDataTypes = false;

        while (reader.Read())
        {
            switch (reader.TokenType, reader.CurrentDepth)
            {
                case (JsonTokenType.PropertyName, 1):
                    rootProperty = reader.GetString();
                    break;
                case (JsonTokenType.StartArray, 1):
                    inDataTypes = IsProperty(rootProperty, "dataTypes");
                    // The app keeps the last of duplicate properties.
                    if (inDataTypes)
                        dataTypes = [];
                    break;
                case (JsonTokenType.EndArray, 1):
                    inDataTypes = false;
                    break;
                case (JsonTokenType.StartObject, 2) when inDataTypes:
                    dataTypes.Add(ReadDataType(ref reader));
                    break;
            }
        }

        return dataTypes;
    }

    /// <summary>Reads the data type object the reader is on, leaving the reader on its end.</summary>
    private static DataType ReadDataType(ref Utf8JsonReader reader)
    {
        var dataType = new DataType();
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var name = reader.GetString();
            var nameStart = (int)reader.TokenStartIndex;
            // The name as written, escapes included, plus its quotes.
            var nameEnd = nameStart + reader.ValueSpan.Length + 2;
            reader.Read();
            var valueStart = (int)reader.TokenStartIndex;
            var value = JsonElement.ParseValue(ref reader);
            var property = new Property(nameStart, nameEnd, valueStart, (int)reader.BytesConsumed, value);

            dataType.Last = property;
            if (IsProperty(name, "id"))
                dataType.Id = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            else if (IsProperty(name, ContributorsName))
                dataType.Contributors = property;
            else if (IsProperty(name, LegacyContributorsName))
                dataType.LegacyContributors = property;
            else if (IsProperty(name, ReadActionName))
                dataType.ReadAction = property;
            else if (IsProperty(name, WriteActionName))
                dataType.WriteAction = property;
            else if (IsProperty(name, "minCount"))
                dataType.MinCount = ReadMinCount(value);
            else if (IsProperty(name, "taskIds"))
                dataType.TaskIds = property.Strings;
        }

        return dataType;
    }

    /// <summary>The count when the value is a whole number, otherwise null: the app cannot read it.</summary>
    private static int? ReadMinCount(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number
        && value.TryGetDouble(out var number)
        && number >= int.MinValue
        && number <= int.MaxValue
        && Math.Floor(number) >= number
            ? (int)number
            : null;

    private static bool IsAppOwned(List<string?>? contributors) => contributors is [AppOwned];

    /// <summary>
    /// Replaces what a list holds with <c>"app:owned"</c>, keeping the brackets and the spacing inside them as
    /// written. A value that is not a list, or holds nothing, is replaced as a whole.
    /// </summary>
    private static Edit ReplaceList(byte[] json, Property property)
    {
        if (property.Value.ValueKind == JsonValueKind.Array)
        {
            var start = property.ValueStart + 1;
            while (start < property.ValueEnd && IsWhitespace(json[start]))
                start++;
            var end = property.ValueEnd - 1;
            while (end > start && IsWhitespace(json[end - 1]))
                end--;
            if (start < end)
                return new Edit(start, end, $"\"{AppOwned}\"");
        }

        return new Edit(property.ValueStart, property.ValueEnd, $"[\"{AppOwned}\"]");
    }

    /// <summary>
    /// Adds properties after <paramref name="last"/>, the last property of an object, each written like it: on a
    /// line of its own with the same indentation when it is, and with the same spacing around the colon.
    /// </summary>
    private static Edit Append(byte[] json, Property last, List<(string Name, string Value)> properties)
    {
        var separatorStart = last.NameStart;
        while (separatorStart > 0 && IsWhitespace(json[separatorStart - 1]))
            separatorStart--;
        var separator = Encoding.UTF8.GetString(json, separatorStart, last.NameStart - separatorStart);

        var colon = Encoding.UTF8.GetString(json, last.NameEnd, last.ValueStart - last.NameEnd);
        if (colon.Trim() != ":")
            colon = ": ";

        return new Edit(
            last.ValueEnd,
            last.ValueEnd,
            string.Concat(properties.Select(property => $",{separator}\"{property.Name}\"{colon}{property.Value}"))
        );
    }

    /// <summary>The text of <paramref name="json"/> with the edits made</summary>
    private static string Apply(byte[] json, List<Edit> edits)
    {
        var result = new List<byte>(json.Length + 128 * edits.Count);
        var copied = 0;
        foreach (var edit in edits.OrderBy(edit => edit.Start).ThenBy(edit => edit.End))
        {
            result.AddRange(json.AsSpan(copied, edit.Start - copied));
            result.AddRange(Encoding.UTF8.GetBytes(edit.Replacement));
            copied = edit.End;
        }
        result.AddRange(json.AsSpan(copied));
        return Encoding.UTF8.GetString([.. result]);
    }

    private static bool IsWhitespace(byte value) => value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';

    private static bool IsProperty(string? name, string property) =>
        string.Equals(name, property, StringComparison.OrdinalIgnoreCase);

    /// <param name="Id">The task's id</param>
    /// <param name="SignatureDataType">The id in <c>signatureDataType</c>, or null without the element</param>
    /// <param name="SigneeStatesDataType">The id in <c>signeeStatesDataTypeId</c>, or null without the element</param>
    /// <param name="RunDefaultValidator">Null when the app cannot read the value</param>
    /// <param name="HasSignees">Whether the task has a signee provider whose signees it keeps the states of</param>
    private sealed record SigningTask(
        string Id,
        string? SignatureDataType,
        string? SigneeStatesDataType,
        bool? RunDefaultValidator,
        bool HasSignees
    );

    /// <summary>A change to a data type, in the words of the message that reports it</summary>
    private sealed record Change(string DataTypeId, string Properties, string Value, string Why);

    private sealed record Edit(int Start, int End, string Replacement);

    /// <param name="NameStart">The position of the name's opening quote</param>
    /// <param name="NameEnd">The position after the name's closing quote</param>
    /// <param name="ValueStart">The position of the value's first byte</param>
    /// <param name="ValueEnd">The position after the value's last byte</param>
    private sealed record Property(int NameStart, int NameEnd, int ValueStart, int ValueEnd, JsonElement Value)
    {
        /// <summary>A list as the app holds it, with null for entries that are not strings; null when not a list</summary>
        public List<string?>? Strings { get; } =
            Value.ValueKind == JsonValueKind.Array
                ?
                [
                    .. Value
                        .EnumerateArray()
                        .Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() : null),
                ]
                : null;

        /// <summary>The action the value names, or null when it is blank or not a string</summary>
        public string? Action { get; } =
            Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(Value.GetString())
                ? Value.GetString()
                : null;
    }

    private sealed class DataType
    {
        public string? Id { get; set; }

        /// <summary>The last property of the object, which new ones are added after</summary>
        public Property? Last { get; set; }

        public Property? Contributors { get; set; }

        public Property? LegacyContributors { get; set; }

        public Property? ReadAction { get; set; }

        public Property? WriteAction { get; set; }

        /// <summary>0 when absent, and null when the app cannot read it</summary>
        public int? MinCount { get; set; } = 0;

        /// <summary>The entries of <c>taskIds</c>, or null when it is absent or not a list</summary>
        public List<string?>? TaskIds { get; set; }

        /// <summary>The list the app uses: the legacy spelling when it lists anything, otherwise the current one</summary>
        public List<string?>? EffectiveContributors =>
            LegacyContributors is { Strings: { Count: > 0 } legacy } ? legacy : Contributors?.Strings;
    }
}
