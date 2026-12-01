using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade.v8Tov9.PolicyMigration;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Gives the data types that a signing task keeps its signatures and signee states in the settings the v9 build
/// requires of them, and makes a signing task require a signature:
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
/// In a task in which neither the signing validator nor the <c>minCount</c> of the signature data type requires a
/// signature (ALTINNAPP1031): <c>runDefaultValidator</c> in the task's signature configuration, and a
/// <c>minCount</c> of 1 on the data type when the task has no signee provider whose signees must sign. The app
/// frontend signs before it sends an instance on, so this is what the task already assumes. A task that does not
/// list the <c>sign</c> action, one whose <c>runDefaultValidator</c> is written out as false, and one whose
/// <c>minCount</c> would then apply in a task that is not changed, get a to-do instead.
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
/// Both files are edited in place, so their formatting and order are kept.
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

        string processText;
        bool processHadBom;
        ProcessContent process;
        try
        {
            (processText, processHadBom) = Utf8TextFile.Decode(await File.ReadAllBytesAsync(processFile));
            process = ReadProcess(processText);
        }
        catch (Exception ex) when (ex is DecoderFallbackException or XmlException)
        {
            messages.Todo($"Could not read {ProcessPath} ({ex.Message}); if the app has a signing task, {ManualCheck}");
            return new MigrationResult(messages);
        }

        var tasks = process.SigningTasks;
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

        var unsigned = tasks.Select(task => FindUnenforced(task, dataTypes)).OfType<Unenforced>().ToList();
        var updatedProcess = PlanRequiredSignatures(processText, process, dataTypes, unsigned, edits);

        foreach (var dataType in dataTypes)
        {
            if (dataType.Added.Count > 0 && dataType.Last is { } last)
                edits.Add(Append(json, last, dataType.Added));
        }

        if (edits.Count > 0)
            await Utf8TextFile.Write(metadataFile, Apply(json, edits), hadBom);
        if (updatedProcess is not null)
            await Utf8TextFile.Write(processFile, updatedProcess, processHadBom);

        var contributorsThenActions = changes
            .GroupBy(change => (change.Properties, change.Value, change.Why))
            .OrderBy(change => change.Key.Why == WhyActions);
        foreach (var change in contributorsThenActions)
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

        foreach (var task in unsigned.Where(task => task.LeftBecause is null))
            messages.Warn(DescribeRequired(task));

        foreach (var left in unsigned.Where(task => task.LeftBecause is not null))
        {
            // A minCount set for another task changes what is left to do in a task that shares the data type.
            if (FindUnenforced(left.Task, dataTypes) is not { } task)
                continue;

            messages.Todo(
                $"Nothing in the configuration of signing task '{task.Task.Id}' requires a signature: {task.Reason}. "
                    + $"The upgrade leaves it as it is, since {left.LeftBecause}. {task.Fix}, unless a validator of "
                    + "the app's own requires the signatures."
            );
        }

        return new MigrationResult(messages);
    }

    /// <summary>
    /// Decides, for each task that requires no signature, whether the upgrade makes it require one, and adds the
    /// edits to applicationmetadata.json that do. Returns the text of process.bpmn with the validator added to the
    /// tasks that need it, or null when process.bpmn stays as it is.
    /// </summary>
    private static string? PlanRequiredSignatures(
        string processText,
        ProcessContent process,
        List<DataType> dataTypes,
        List<Unenforced> unsigned,
        List<Edit> edits
    )
    {
        foreach (var task in unsigned)
        {
            if (!task.Task.ListsSign)
            {
                task.LeftBecause =
                    "the task does not list the sign action, so requiring a signature would leave no way to "
                    + "complete it";
            }
            else if (task.Task is { HasValidatorElement: true, RunDefaultValidator: false })
            {
                task.LeftBecause = "<altinn:runDefaultValidator> is written out as false";
            }
        }

        // A minCount applies in every task the data type's taskIds list, and in every signing task that runs the
        // signing validator on the data type. It is set only when the upgrade changes all of them.
        foreach (
            var sharing in unsigned
                .Where(task => task.LeftBecause is null && task.NeedsMinCount)
                .GroupBy(t => t.Signatures)
        )
        {
            var dataType = sharing.Key;
            var changed = unsigned
                .Where(task => task.LeftBecause is null && task.Signatures == dataType)
                .Select(task => task.Task.Id)
                .ToHashSet(StringComparer.Ordinal);
            var others = dataTypes
                .Where(other => other.Id == dataType.Id)
                .SelectMany(other => other.TaskIds ?? [])
                .OfType<string>()
                .Where(process.TaskIds.Contains)
                .Concat(
                    process
                        .SigningTasks.Where(task =>
                            task.SignatureDataType == dataType.Id && task.RunDefaultValidator is true
                        )
                        .Select(task => task.Id)
                )
                .Where(task => !changed.Contains(task))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (others.Count == 0)
                continue;

            foreach (var task in sharing)
            {
                task.LeftBecause =
                    $"a minCount on the data type '{dataType.Id}' would apply in task(s) "
                    + $"{string.Join(", ", others.Select(other => $"'{other}'"))} as well";
            }
        }

        string? updatedProcess = null;
        var withoutValidator = unsigned
            .Where(task => task is { LeftBecause: null, Task.HasValidatorElement: false })
            .Select(task => task.Task)
            .ToList();
        if (withoutValidator.Count > 0)
        {
            updatedProcess = AddValidators(processText, process, withoutValidator);
            if (updatedProcess is null)
            {
                foreach (var task in unsigned.Where(task => task.LeftBecause is null))
                    task.LeftBecause = $"it could not add <altinn:runDefaultValidator> to {ProcessPath} safely";
            }
        }

        var setsMinCount = unsigned
            .Where(task => task.LeftBecause is null && task.NeedsMinCount)
            .Select(task => task.Signatures)
            .Distinct();
        foreach (var dataType in setsMinCount)
        {
            if (dataType.MinCountProperty is { } minCount)
                edits.Add(new Edit(minCount.ValueStart, minCount.ValueEnd, "1"));
            else
                dataType.Added.Add(("minCount", "1"));
            dataType.MinCount = 1;
        }

        return updatedProcess;
    }

    private static string DescribeRequired(Unenforced task)
    {
        var done = new List<string>();
        if (!task.Task.HasValidatorElement)
        {
            done.Add(
                "added <altinn:runDefaultValidator>true</altinn:runDefaultValidator> to its "
                    + $"<altinn:signatureConfig> in {ProcessPath}"
            );
        }

        if (task.NeedsMinCount)
            done.Add($"set minCount to 1 on data type '{task.Signatures.Id}' in {MetadataPath}");

        var requires = task.Task.HasSignees ? "a signature from every signee" : "a signature";
        return $"Signing task '{task.Task.Id}' now requires {requires} before the instance can move on: the upgrade "
            + $"{string.Join(" and ", done)}. Change {(done.Count > 1 ? "both" : "it")} back if an instance is meant "
            + "to leave the task unsigned.";
    }

    /// <summary>
    /// Adds <c>runDefaultValidator</c> as the last element of the signature configuration of each task, written
    /// like the element before it. Returns null when the result is not the process with only those elements added.
    /// </summary>
    private static string? AddValidators(string text, ProcessContent process, List<SigningTask> tasks)
    {
        const string ConfigName = "signatureConfig";
        var lineStarts = ServiceTaskElementMigration.LineStarts(text);
        var insertions = new List<(int Position, string Text)>();
        foreach (var task in tasks)
        {
            // The reader places an element at the first character of its name, just after the '<'.
            if (ElementNameStart(text, lineStarts, task.Config) is not { } nameStart)
                return null;

            var nameEnd = nameStart;
            while (nameEnd < text.Length && !char.IsWhiteSpace(text[nameEnd]) && text[nameEnd] is not ('/' or '>'))
                nameEnd++;
            var qualifiedName = text[nameStart..nameEnd];
            if (qualifiedName != ConfigName && !qualifiedName.EndsWith(":" + ConfigName, StringComparison.Ordinal))
                return null;

            // A signature configuration holds no other, so the first closing tag of the same name after it is
            // its own. A look-alike in a comment or CDATA section is caught by the comparison after the edit.
            var closeStart = ServiceTaskElementMigration.FindClosingTag(text, qualifiedName, nameEnd);
            if (closeStart < 0)
                return null;

            var prefix = qualifiedName[..^ConfigName.Length];
            var element = $"<{prefix}runDefaultValidator>true</{prefix}runDefaultValidator>";

            var lineStart = closeStart;
            while (lineStart > 0 && text[lineStart - 1] is ' ' or '\t')
                lineStart--;
            if (lineStart == 0 || text[lineStart - 1] is not ('\n' or '\r'))
            {
                insertions.Add((closeStart, element));
                continue;
            }

            var newline = text[lineStart - 1] == '\r' ? "\r" : "\n";
            if (newline == "\n" && lineStart > 1 && text[lineStart - 2] == '\r')
                newline = "\r\n";
            var indentation =
                Indentation(text, lineStarts, task.Config.Elements().LastOrDefault())
                ?? text[lineStart..closeStart] + "  ";
            insertions.Add((lineStart, indentation + element + newline));
        }

        var result = new StringBuilder(text);
        foreach (var (position, inserted) in insertions.OrderByDescending(insertion => insertion.Position))
            result.Insert(position, inserted);
        var updated = result.ToString();

        foreach (var task in tasks)
            task.Config.Add(new XElement(_altinnNs + "runDefaultValidator", "true"));
        try
        {
            return XNode.DeepEquals(process.Document, XDocument.Parse(updated)) ? updated : null;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>Where the name of <paramref name="element"/> starts in the text, or null when it is not there.</summary>
    private static int? ElementNameStart(string text, List<int> lineStarts, XElement element)
    {
        if (element is not IXmlLineInfo { LineNumber: > 0 } lineInfo || lineInfo.LineNumber > lineStarts.Count)
            return null;

        var nameStart = lineStarts[lineInfo.LineNumber - 1] + lineInfo.LinePosition - 1;
        return nameStart >= 1 && nameStart < text.Length && text[nameStart - 1] == '<' ? nameStart : null;
    }

    /// <summary>The indentation of an element that starts its line, otherwise null.</summary>
    private static string? Indentation(string text, List<int> lineStarts, XElement? element)
    {
        if (element is null || ElementNameStart(text, lineStarts, element) is not { } nameStart)
            return null;

        var lineStart = lineStarts[((IXmlLineInfo)element).LineNumber - 1];
        var indentation = text[lineStart..(nameStart - 1)];
        return string.IsNullOrWhiteSpace(indentation) ? indentation : null;
    }

    /// <summary>
    /// Adds the edits that make <paramref name="dataType"/> app-owned and require an action to read and to write,
    /// with what they change. A setting the data type already has is left as written.
    /// </summary>
    private static void Plan(byte[] json, DataType dataType, List<Edit> edits, List<Change> changes)
    {
        var id = dataType.Id ?? "<unknown>";
        var added = dataType.Added;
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
    }

    /// <summary>
    /// Why nothing requires a signature in the task and what would, or null when something does. The signing
    /// validator runs only with <c>runDefaultValidator</c>, and requires the <c>minCount</c> of the signature data
    /// type and a signature from every signee of a signee provider; apart from it, a data type's <c>minCount</c>
    /// applies only in the tasks its <c>taskIds</c> lists. A configuration the app cannot read is left to the build
    /// checks that report it.
    /// </summary>
    private static Unenforced? FindUnenforced(SigningTask task, List<DataType> dataTypes)
    {
        if (
            task.SignatureDataType is not { } signatureDataTypeId
            || dataTypes.Find(dataType => dataType.Id == signatureDataTypeId)
                is not { MinCount: { } minCount } signatureDataType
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
        var needsMinCount = minCount <= 0 && !task.HasSignees;
        if (runDefaultValidator)
        {
            return new Unenforced(
                task,
                signatureDataType,
                needsMinCount,
                $"{signatures} has no minCount above 0, and the task has no signee provider whose signees must sign",
                $"Set {setMinCount}"
            );
        }

        if (minCount > 0)
        {
            return new Unenforced(
                task,
                signatureDataType,
                needsMinCount,
                $"{Setting} is not true, and the minCount of {signatures} applies only in a task that its taskIds lists",
                $"Set {Setting} to true"
            );
        }

        return new Unenforced(
            task,
            signatureDataType,
            needsMinCount,
            $"{Setting} is not true, and {signatures} has no minCount above 0",
            task.HasSignees
                ? $"Set {Setting} to true, which requires every signee to sign"
                : $"Set {Setting} to true, and {setMinCount}"
        );
    }

    /// <summary>
    /// The tasks of the first process, the <c>task</c> and <c>serviceTask</c> elements directly in it, and those
    /// of them whose task type is exactly <c>signing</c> and that have a signature configuration, in document order.
    /// </summary>
    private static ProcessContent ReadProcess(string text)
    {
        var doc = XDocument.Parse(text, LoadOptions.SetLineInfo);
        var content = new ProcessContent(doc, [], new HashSet<string>(StringComparer.Ordinal));
        if (doc.Root is not { } definitions || definitions.Name != _bpmnNs + "definitions")
            return content;

        var process = definitions.Element(_bpmnNs + "process");
        var candidates =
            process?.Elements().Where(e => e.Name == _bpmnNs + "task" || e.Name == _bpmnNs + "serviceTask") ?? [];
        foreach (var task in candidates)
        {
            if (task.Attribute("id")?.Value is not { Length: > 0 } taskId)
                continue;

            content.TaskIds.Add(taskId);
            if (
                task.Element(_bpmnNs + "extensionElements")?.Element(_altinnNs + "taskExtension") is not { } extension
                || extension.Element(_altinnNs + "taskType")?.Value != "signing"
                || extension.Element(_altinnNs + "signatureConfig") is not { } config
            )
            {
                continue;
            }

            var signeeStates = config.Element(_altinnNs + "signeeStatesDataTypeId");
            var validator = config.Element(_altinnNs + "runDefaultValidator");
            content.SigningTasks.Add(
                new SigningTask(
                    taskId,
                    config,
                    config.Element(_altinnNs + "signatureDataType")?.Value,
                    signeeStates?.Value,
                    ReadBoolean(validator),
                    HasValidatorElement: validator is not null,
                    // The app resolves signees only when both are set, and checks them for null only.
                    HasSignees: signeeStates is not null && config.Element(_altinnNs + "signeeProviderId") is not null,
                    // The app frontend offers signing only in a task that lists the action, matched exactly.
                    ListsSign: extension
                        .Elements(_altinnNs + "actions")
                        .Elements(_altinnNs + "action")
                        .Any(action => action.Value == "sign")
                )
            );
        }

        return content;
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
                (dataType.MinCount, dataType.MinCountProperty) = (ReadMinCount(value), property);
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

    /// <param name="Document">The process as parsed, with the position of each element</param>
    /// <param name="SigningTasks">The signing tasks that have a signature configuration</param>
    /// <param name="TaskIds">The ids of every task, which a data type's <c>taskIds</c> can name</param>
    private sealed record ProcessContent(XDocument Document, List<SigningTask> SigningTasks, HashSet<string> TaskIds);

    /// <param name="Id">The task's id</param>
    /// <param name="Config">The task's first <c>signatureConfig</c> element</param>
    /// <param name="SignatureDataType">The id in <c>signatureDataType</c>, or null without the element</param>
    /// <param name="SigneeStatesDataType">The id in <c>signeeStatesDataTypeId</c>, or null without the element</param>
    /// <param name="RunDefaultValidator">Null when the app cannot read the value</param>
    /// <param name="HasValidatorElement">Whether <c>runDefaultValidator</c> is written out</param>
    /// <param name="HasSignees">Whether the task has a signee provider whose signees it keeps the states of</param>
    /// <param name="ListsSign">Whether the task lists the <c>sign</c> action</param>
    private sealed record SigningTask(
        string Id,
        XElement Config,
        string? SignatureDataType,
        string? SigneeStatesDataType,
        bool? RunDefaultValidator,
        bool HasValidatorElement,
        bool HasSignees,
        bool ListsSign
    );

    /// <summary>A signing task in which nothing requires a signature</summary>
    /// <param name="Signatures">The data type the task keeps its signatures in</param>
    /// <param name="NeedsMinCount">
    /// Whether the signing validator requires a signature in the task only with a <c>minCount</c> on the data type
    /// </param>
    /// <param name="Reason">Why nothing requires a signature</param>
    /// <param name="Fix">What would</param>
    private sealed record Unenforced(
        SigningTask Task,
        DataType Signatures,
        bool NeedsMinCount,
        string Reason,
        string Fix
    )
    {
        /// <summary>Why the upgrade leaves the task as it is, or null when it makes the task require a signature</summary>
        public string? LeftBecause { get; set; }
    }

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

        public Property? MinCountProperty { get; set; }

        /// <summary>The properties to add after the last one</summary>
        public List<(string Name, string Value)> Added { get; } = [];

        /// <summary>The entries of <c>taskIds</c>, or null when it is absent or not a list</summary>
        public List<string?>? TaskIds { get; set; }

        /// <summary>The list the app uses: the legacy spelling when it lists anything, otherwise the current one</summary>
        public List<string?>? EffectiveContributors =>
            LegacyContributors is { Strings: { Count: > 0 } legacy } ? legacy : Contributors?.Strings;
    }
}
