using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade.v8Tov9.PolicyMigration;
using Altinn.Studio.Common.Domain.App;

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
/// In a task in which no <c>minCount</c> above 0 on the signature data type applies (ALTINNAPP1031): a
/// <c>minCount</c> of 1 on the data type, which applies in a task that the data type's <c>taskIds</c> lists and in
/// a task whose signing validator runs. A task with a signee provider gets <c>runDefaultValidator</c> too, which
/// requires every signee to sign. A task without one does not: the count then applies through <c>taskIds</c>, and
/// the signing validator fails for a signature with neither a national identity number nor an organisation number,
/// such as a system user's. The app frontend signs before it sends an instance on, so this is what the task
/// already assumes. A data type without <c>taskIds</c> gets the task as its <c>taskIds</c>. A task that does not
/// list <c>sign</c>, one whose <c>runDefaultValidator</c> is written out as false, one whose data type's
/// <c>taskIds</c> list other tasks only, one whose <c>minCount</c> would then apply in a task that is not changed,
/// and one that shares its signature data type with an earlier signing task or with a task of another type, get
/// a to-do instead.
/// </item>
/// <item>
/// Each signing task needs a signature data type of its own. A signing task that does not list <c>sign</c> and
/// names the data type of a later signing task that does gets one, when the task shows the same with it.
/// </item>
/// </list>
///
/// A task of another type that has a signature configuration keeps signatures too: the sign action stores one
/// there whatever the task's type. Its signature data type gets the same settings and the same grant, and nothing
/// else about the task is changed, since only a signing task keeps signee states and validates its signatures.
///
/// The conditions are those of SigningTaskUtils and ProcessDataTypeUtils in Altinn.App.Analyzers, for every signing
/// task, whether or not an instance can reach it; only a task an instance can reach counts as earlier than
/// another. Both files are read the way the app reads them: process.bpmn with
/// the first process, the task type matched exactly and the first occurrence of each single-valued element;
/// applicationmetadata.json with property names matched case-insensitively, the last of a duplicate property
/// winning, and the first data type with an id being the one used.
///
/// This runs before <see cref="DataTypeTaskIdsMigration"/> and <see cref="AllowedContributorsMigration"/>, which
/// accept no later change to the data types they have edited. So a data type's tasks are read as the first of
/// them leaves them: from <c>taskIds</c>, or from a <c>taskId</c> when there is no <c>taskIds</c>. A contributor
/// list is set under the spelling the data type has, which the second renames.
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

    private const string NotUtf8 = "the file is not valid UTF-8";

    private const string NotForSigning = "If no one signs in the task, a task type other than signing fits it.";

    private const string NeitherWithOwnValidator =
        "Neither is needed when a validator of the app's own requires the signatures.";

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

    public static async Task<MigrationResult> Plan(string projectFolder)
    {
        var messages = new List<UpgradeFinding>();

        var processFile = UpgradeApp.Find(projectFolder, AppPaths.Process);
        var metadataFile = UpgradeApp.Find(projectFolder, AppPaths.Metadata);
        if (processFile is null || metadataFile is null)
            return new MigrationResult(messages);

        var processAsRead = await File.ReadAllBytesAsync(processFile);
        if (!AppFileText.TryDecode(processAsRead, out var processText, out var processHadBom))
        {
            messages.Todo(
                "unreadableProcess",
                $"Could not read {ProcessPath} ({NotUtf8}); if the app has a signing task, {ManualCheck}",
                AppPaths.Process
            );
            return new MigrationResult(messages);
        }

        ProcessContent process;
        try
        {
            process = ReadProcess(processText);
        }
        catch (XmlException ex)
        {
            messages.Todo(
                "unreadableProcess",
                $"Could not read {ProcessPath} ({ex.Message}); if the app has a signing task, {ManualCheck}",
                AppPaths.Process
            );
            return new MigrationResult(messages);
        }

        var tasks = process.SigningTasks;
        if (tasks.Count == 0 && process.OtherTasksWithSignatures.Count == 0)
            return new MigrationResult(messages);

        var metadataAsRead = await File.ReadAllBytesAsync(metadataFile);
        if (!AppFileText.TryDecode(metadataAsRead, out var metadataText, out var hadBom))
        {
            messages.Todo("unreadableMetadata", $"Could not read {MetadataPath} ({NotUtf8}); {ManualCheck}");
            return new MigrationResult(messages);
        }

        var json = Encoding.UTF8.GetBytes(metadataText);
        List<DataType> dataTypes;
        try
        {
            dataTypes = ReadDataTypes(json);
        }
        // A string that holds half a surrogate pair cannot be read.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            messages.Todo("unreadableMetadata", $"Could not read {MetadataPath} ({ex.Message}); {ManualCheck}");
            return new MigrationResult(messages);
        }

        var separated = SeparateSignatures(processText, process, json, dataTypes);
        if (separated is not null)
        {
            (processText, json) = (separated.ProcessText, separated.Json);
            process = ReadProcess(processText);
            tasks = process.SigningTasks;
            dataTypes = ReadDataTypes(json);
        }

        var others = process.OtherTasksWithSignatures;
        var signingDataTypes = tasks
            .SelectMany(task => new[] { task.SignatureDataType, task.SigneeStatesDataType })
            .Concat(others.Select(task => task.SignatureDataType))
            .OfType<string>()
            .Select(id => dataTypes.Find(dataType => dataType.Id == id))
            .OfType<DataType>()
            .Distinct()
            .ToList();

        var edits = new List<Edit>();
        var changes = new List<Change>();
        foreach (var dataType in signingDataTypes)
            Plan(json, dataType, edits, changes);

        var sharing = FindSharing(process, dataTypes);
        var unsigned = tasks.Select(task => FindUnenforced(task, dataTypes)).OfType<Unenforced>().ToList();
        var sharingWithOtherTasks = FindSharingWithOtherTasks(process, dataTypes, sharing);
        var updatedProcess = PlanRequiredSignatures(processText, process, dataTypes, unsigned, sharing, edits);

        foreach (var dataType in dataTypes)
        {
            if (dataType.Added.Count > 0 && dataType.Last is { } last)
                edits.Add(Append(json, last, dataType.Added));
        }

        var requiredActions = signingDataTypes
            .SelectMany(dataType =>
                new[]
                {
                    (Action: dataType.ReadAction?.Action ?? DefaultAction, ToRead: true),
                    (Action: dataType.WriteAction?.Action ?? DefaultAction, ToRead: false),
                }
            )
            .GroupBy(required => required.Action, StringComparer.Ordinal)
            .Select(required => new ServiceOwnerPolicyMigrator.SigningDataAction(
                required.Key,
                ToRead: required.Any(use => use.ToRead),
                ToWrite: required.Any(use => !use.ToRead)
            ))
            .ToList();
        var policy =
            requiredActions.Count > 0
                ? await new ServiceOwnerPolicyMigrator(projectFolder).GrantSigningDataActions(requiredActions)
                : new MigrationResult();
        var policyMessages = policy.Findings;

        var fileEdits = new List<WorkspaceEdit>(policy.Edits);
        if (edits.Count > 0 || separated is not null)
        {
            fileEdits.Add(
                WorkspaceEdit.Replace(metadataFile, metadataAsRead, AppFileText.Encode(Apply(json, edits), hadBom))
            );
        }

        if (updatedProcess is not null || separated is not null)
        {
            fileEdits.Add(
                WorkspaceEdit.Replace(
                    processFile,
                    processAsRead,
                    AppFileText.Encode(updatedProcess ?? processText, processHadBom)
                )
            );
        }

        var contributorsThenActions = changes
            .GroupBy(change => (change.Properties, change.Value, change.Why))
            .OrderBy(change => change.Key.Why == WhyActions);
        foreach (var change in contributorsThenActions)
        {
            messages.Warn(
                change.Key.Why == WhyActions ? "requiredActions" : "madeAppOwned",
                $"Set {change.Key.Properties} to {change.Key.Value} on data type(s) "
                    + $"{string.Join(", ", change.Select(c => $"'{c.DataTypeId}'"))} in {MetadataPath}. {change.Key.Why}"
            );
        }

        messages.AddRange(policyMessages);
        foreach (var task in others)
        {
            if (
                dataTypes.Exists(dataType => dataType.Id == task.SignatureDataType)
                && (policyMessages.Count > 0 || changes.Exists(change => change.DataTypeId == task.SignatureDataType))
            )
            {
                messages.Warn(
                    "otherTaskSignatures",
                    $"Task '{task.Id}' is not a signing task and has a <altinn:signatureConfig>, so the sign action "
                        + $"stores signatures in the data type '{task.SignatureDataType}' there too. The upgrade "
                        + "treats that data type as it does the signature data type of a signing task."
                );
            }
        }

        if (separated is not null)
            messages.AddRange(separated.Messages);

        foreach (var task in unsigned.Where(task => task.LeftBecause is null))
            messages.Add(DescribeRequired(task, tasks));

        // A task that shares its signature data type with an earlier one is told about that instead, whatever the
        // upgrade set on the data type for the earlier task.
        foreach (var task in unsigned.Where(task => task.LeftBecause is not null && !sharing.ContainsKey(task.Task)))
        {
            // Another task's minCount on the same data type leaves this one something else to do.
            if (task.Describe() is not var (reason, fix))
                continue;

            messages.Todo(
                "requiresNoSignature",
                $"Nothing in the configuration of signing task '{task.Task.Id}' requires a signature: {reason}. "
                    + $"The upgrade does not change that, since {task.LeftBecause}. "
                    + (
                        task.FixInstead?.Invoke(fix)
                        ?? $"{fix}, unless a validator of the app's own requires the signatures."
                    )
            );
        }

        foreach (var (task, earlier) in sharing)
        {
            messages.Todo(
                "sharedSignatureDataType",
                $"Signing task '{task.Id}' names the data type '{task.SignatureDataType}' in "
                    + $"<altinn:signatureDataType>, as signing task '{earlier.Id}' does, and the upgrade leaves it as "
                    + "it is. Each signing task needs a signature data type of its own, which lists the task in "
                    + "its taskIds and has a minCount of at least 1"
                    + (
                        task.ListsSign
                            ? $", unless a validator of the app's own requires the signatures of '{task.Id}'."
                            : $". '{task.Id}' does not list the sign action. {NotForSigning}"
                    )
            );
        }

        foreach (var (task, earlier) in sharingWithOtherTasks)
        {
            messages.Todo(
                "sharedSignatureDataType",
                $"Signing task '{task.Id}' names the data type '{task.SignatureDataType}' in "
                    + $"<altinn:signatureDataType>, as task '{earlier.Id}', of another type than signing, does, and "
                    + "the upgrade leaves it as it is. Each signing task needs a signature data type of its own, "
                    + "which lists the task in its taskIds and has a minCount of at least 1, unless a validator of "
                    + $"the app's own requires the signatures of '{task.Id}'."
            );
        }

        var named = tasks
            .SelectMany(task =>
                new[]
                {
                    (Task: $"Signing task '{task.Id}'", Setting: "signatureDataType", Id: task.SignatureDataType),
                    (
                        Task: $"Signing task '{task.Id}'",
                        Setting: "signeeStatesDataTypeId",
                        Id: task.SigneeStatesDataType
                    ),
                }
            )
            .Concat(
                others.Select(task =>
                    (Task: $"Task '{task.Id}'", Setting: "signatureDataType", Id: task.SignatureDataType)
                )
            );
        foreach (var (task, setting, id) in named)
        {
            if (string.IsNullOrEmpty(id) || dataTypes.Exists(dataType => dataType.Id == id))
                continue;

            messages.Todo(
                "unknownDataType",
                $"{task} names the data type '{id}' in <altinn:{setting}>, and {MetadataPath} "
                    + $"has no data type with that id, so the upgrade could not set it up. Add the data type "
                    + $"with {ContributorsName} of [\"{AppOwned}\"], and with {ReadActionName} and "
                    + $"{WriteActionName} of an action that policy.xml grants to the service owner only."
            );
        }

        return new MigrationResult(messages, fileEdits);
    }

    /// <summary>
    /// Gives a signing task that does not list <c>sign</c> a signature data type of its own when it names the data
    /// type of a signing task that lists <c>sign</c> and that it is earlier than (see <see cref="FindSharing"/>):
    /// a data type added after the shared one, which the task's <c>signatureDataType</c> then names. Only when no
    /// task with the same data type is earlier than the task, so that the task shows the same with a data type of
    /// its own, and only when no task of another type keeps signatures in the shared data type. The task still
    /// gets a to-do, since it cannot require a signature that no one can make.
    /// Returns null when no task is changed, or when process.bpmn could not be changed safely.
    /// </summary>
    private static Separated? SeparateSignatures(
        string processText,
        ProcessContent process,
        byte[] json,
        List<DataType> dataTypes
    )
    {
        // An id that process.bpmn names is taken too, also when no data type has it: a data type added under it
        // would become the one that is named there.
        var taken = dataTypes
            .Select(dataType => dataType.Id)
            .OfType<string>()
            .Concat(
                process
                    .Document.Descendants()
                    .Where(element => element.Name.Namespace == _altinnNs && !element.HasElements)
                    .Select(element => element.Value)
            )
            .ToHashSet(StringComparer.Ordinal);
        var lineStarts = ServiceTaskElementMigration.LineStarts(processText);
        var processEdits = new List<(int Start, int End, XElement Element, string Text)>();
        var metadataEdits = new List<Edit>();
        var messages = new List<UpgradeFinding>();
        var named = new List<(string Task, string DataType)>();
        foreach (
            var sameDataType in process
                .SigningTasks.GroupBy(task => task.SignatureDataType, StringComparer.Ordinal)
                .Where(tasks => tasks.Count() > 1)
        )
        {
            // With a data type of its own, a task no longer shows the signatures a task of another type keeps in
            // the shared one.
            if (
                process.OtherTasksWithSignatures.Exists(other => other.SignatureDataType == sameDataType.Key)
                || dataTypes.Find(dataType => dataType.Id == sameDataType.Key)
                    is not { Id: { } sharedId, Last: { } last } shared
            )
                continue;

            // A task that got a data type of its own no longer counts for the ones that are left.
            var left = sameDataType.ToList();
            SigningTask? Next() =>
                left.Find(task =>
                    !task.ListsSign
                    && left.TrueForAll(other => !process.Graph.IsEarlier(other.Id, task.Id))
                    && left.Exists(other => other.ListsSign && process.Graph.IsEarlier(task.Id, other.Id))
                );

            while (Next() is { } task)
            {
                left.Remove(task);
                var signs = left.Find(other => other.ListsSign && process.Graph.IsEarlier(task.Id, other.Id));
                var element = task.Config.Element(_altinnNs + "signatureDataType");
                if (signs is null || element is null)
                    continue;

                var ownId = $"{sharedId}-{task.Id}";
                var number = 1;
                while (!taken.Add(ownId))
                    ownId = $"{sharedId}-{task.Id}-{++number}";

                // Written into process.bpmn as it is, so it must need no escaping there.
                if (
                    ownId.AsSpan().ContainsAny('<', '&', '>')
                    || ElementNameStart(processText, lineStarts, element) is not { } nameStart
                    || processText.IndexOf('>', nameStart) is not (>= 0 and var tagEnd)
                    || string.CompareOrdinal(processText, tagEnd + 1, sharedId + "</", 0, sharedId.Length + 2) != 0
                )
                {
                    return null;
                }

                processEdits.Add((tagEnd + 1, tagEnd + 1 + sharedId.Length, element, ownId));
                named.Add((task.Id, ownId));

                var (separator, colon) = Layout(json, last);
                var objectSeparator = WhitespaceBefore(json, shared.Start);
                var closing = WhitespaceBefore(json, shared.End - 1);
                (string Name, string Value)[] properties =
                [
                    ("id", JsonString(ownId)),
                    ("allowedContentTypes", "[\"application/json\"]"),
                    (ContributorsName, $"[\"{AppOwned}\"]"),
                    (ReadActionName, JsonString(shared.ReadAction?.Action ?? DefaultAction)),
                    (WriteActionName, JsonString(shared.WriteAction?.Action ?? DefaultAction)),
                    ("taskIds", $"[{JsonString(task.Id)}]"),
                    ("maxCount", shared.MaxCountProperty is { } maxCount ? Written(json, maxCount) : "0"),
                    ("minCount", "0"),
                ];
                var written = string.Join(
                    ",",
                    properties.Select(property => $"{separator}\"{property.Name}\"{colon}{property.Value}")
                );
                metadataEdits.Add(new Edit(shared.End, shared.End, $",{objectSeparator}{{{written}{closing}}}"));

                messages.Warn(
                    "separatedSignatureDataType",
                    $"Signing task '{task.Id}' named the data type '{sharedId}' in <altinn:signatureDataType>, as "
                        + $"signing task '{signs.Id}' does, and each signing task needs a signature data type of "
                        + $"its own. The upgrade gave '{task.Id}' one: it added the data type '{ownId}' to "
                        + $"{MetadataPath}, with the settings of '{sharedId}', and named it in "
                        + $"<altinn:signatureDataType> of the task in {ProcessPath}."
                );
            }
        }

        if (processEdits.Count == 0)
            return null;

        var updated = new StringBuilder(processText);
        foreach (var (start, end, _, text) in processEdits.OrderByDescending(edit => edit.Start))
            updated.Remove(start, end - start).Insert(start, text);
        var updatedProcess = updated.ToString();

        // The process is read again from the text, so the document is put back as it was.
        var before = processEdits.Select(edit => edit.Element.Value).ToList();
        foreach (var edit in processEdits)
            edit.Element.Value = edit.Text;
        bool onlyThoseChanged;
        try
        {
            onlyThoseChanged = XNode.DeepEquals(process.Document, XDocument.Parse(updatedProcess));
        }
        catch (XmlException)
        {
            onlyThoseChanged = false;
        }

        foreach (var (edit, value) in processEdits.Zip(before))
            edit.Element.Value = value;
        if (!onlyThoseChanged)
            return null;

        return new Separated(updatedProcess, Encoding.UTF8.GetBytes(Apply(json, metadataEdits)), messages, named);
    }

    /// <summary>
    /// The signing tasks that name the signature data type of an earlier signing task, each with the first such
    /// task. Each signing task needs a signature data type of its own. A task is earlier when an instance can
    /// reach it, and can move on from it to the other without rejecting it, since abandoning a signing task
    /// removes its signatures. This is the shared data type case of SigningTaskUtils.
    /// </summary>
    private static Dictionary<SigningTask, SigningTask> FindSharing(ProcessContent process, List<DataType> dataTypes)
    {
        var sharing = new Dictionary<SigningTask, SigningTask>();
        foreach (
            var sameDataType in process
                .SigningTasks.Where(task => dataTypes.Exists(dataType => dataType.Id == task.SignatureDataType))
                .GroupBy(task => task.SignatureDataType, StringComparer.Ordinal)
                .Where(tasks => tasks.Count() > 1)
        )
        {
            foreach (var earlier in sameDataType)
            {
                foreach (var task in sameDataType)
                {
                    if (process.Graph.IsEarlier(earlier.Id, task.Id))
                        sharing.TryAdd(task, earlier);
                }
            }
        }

        return sharing;
    }

    /// <summary>
    /// The signing tasks that require a signature and name the signature data type of an earlier task of another
    /// type, each with the first such task. A task of another type keeps its signatures however an instance leaves
    /// it, so it is earlier whenever an instance can reach it and move on from it to the signing task, and it has
    /// signatures in the data type unless the data type's <c>taskIds</c> leaves it out. A signing task that
    /// requires no signature, or is in <paramref name="sharing"/>, has a to-do already. This is the shared data
    /// type case of SigningTaskUtils for a task of another type.
    /// </summary>
    private static List<(SigningTask Task, OtherTask Earlier)> FindSharingWithOtherTasks(
        ProcessContent process,
        List<DataType> dataTypes,
        Dictionary<SigningTask, SigningTask> sharing
    )
    {
        var sharingWithOtherTasks = new List<(SigningTask Task, OtherTask Earlier)>();
        foreach (var task in process.SigningTasks)
        {
            if (sharing.ContainsKey(task) || !RequiresSignature(task, dataTypes))
                continue;

            var earlier = process.OtherTasksWithSignatures.Find(other =>
                other.SignatureDataType == task.SignatureDataType
                && dataTypes.Exists(dataType =>
                    dataType.Id == task.SignatureDataType
                    && (dataType.TaskIds is not { Count: > 0 } taskIds || taskIds.Contains(other.Id))
                )
                && process.Graph.LeadsTo(other.Id, task.Id)
            );
            if (earlier is not null)
                sharingWithOtherTasks.Add((task, earlier));
        }

        return sharingWithOtherTasks;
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
        Dictionary<SigningTask, SigningTask> sharing,
        List<Edit> edits
    )
    {
        foreach (var task in unsigned)
        {
            if (sharing.TryGetValue(task.Task, out var earlier))
            {
                task.LeftBecause = $"signing task '{earlier.Id}' names the same signature data type";
            }
            else if (!task.Task.ListsSign)
            {
                // An instance can leave a signing task by a plain next as well, which the task's validation applies to.
                task.LeftBecause =
                    "the task does not list the sign action, so requiring a signature would leave no way to "
                    + "complete it";
                task.FixInstead = fix =>
                    $"If the task is for signing, list the sign action in it, and {char.ToLowerInvariant(fix[0])}"
                    + $"{fix[1..]}. {NotForSigning}";
            }
            else if (task.Task is { HasValidatorElement: true, RunDefaultValidator: false })
            {
                task.LeftBecause = "<altinn:runDefaultValidator> is written out as false";
            }
            else if (
                process
                    .OtherTasksWithSignatures.Where(other => other.SignatureDataType == task.Signatures.Id)
                    .Select(other => $"'{other.Id}'")
                    .ToList() is
                { Count: > 0 } others
            )
            {
                // A taskIds for the signing task alone would end signing in the other task, and the signatures
                // made there count for a minCount here.
                task.LeftBecause =
                    $"task(s) {string.Join(", ", others)}, of another type than signing, keep signatures in the "
                    + $"data type '{task.Signatures.Id}' as well";
                task.FixInstead = _ =>
                    "Give the signing task a signature data type of its own, which lists the task in its taskIds "
                    + "and has a minCount of the number of signatures the task needs, unless a validator of the "
                    + "app's own requires the signatures.";
            }
            else if (
                (task.NeedsListing || task.AddsValidator)
                && task.Signatures.TaskIds is { Count: > 0 } listed
                && !listed.Contains(task.Task.Id)
            )
            {
                var listedTasks = string.Join(", ", listed.Select(id => $"'{id}'"));
                task.LeftBecause =
                    $"the taskIds of the data type '{task.Signatures.Id}' do not list the task, and list "
                    + $"{listedTasks}, where a minCount on the data type applies";

                // The signing validator requires signatures that the task can only keep in a data type that lists
                // it, so the data type comes first. The minCount goes on the data type the task ends up with.
                task.FixInstead = task.AddsValidator
                    ? _ =>
                        "A data type's data can change only in the tasks that its taskIds lists. Give the task a "
                        + "signature data type of its own, which lists the task in its taskIds and has a minCount "
                        + $"of at least 1. Or, if no other task uses the data type '{task.Signatures.Id}', replace "
                        + "what its taskIds list with the task"
                        + (task.NeedsMinCount ? ", and set its minCount to at least 1. " : ". ")
                        + $"Then {Unenforced.TurnValidatorOn}, unless a validator of the app's own requires the "
                        + "signatures."
                    : _ =>
                        "Give the task a signature data type of its own, which lists the task in its taskIds and "
                        + "has a minCount of the number of signatures the task needs. Or, if no other task uses "
                        + $"the data type '{task.Signatures.Id}', replace what its taskIds list with the task, and "
                        + "set its minCount, unless a validator of the app's own requires the signatures.";
            }
        }

        // The data of a data type with taskIds can change in those tasks only, and its minCount applies in each of
        // them. So a data type gets taskIds only when every signing task that uses it gets its signatures required
        // through them.
        var listing = unsigned
            .Where(task => task.LeftBecause is null && task.NeedsListing)
            .GroupBy(task => task.Signatures)
            .ToList();
        foreach (var sameDataType in listing)
        {
            var dataType = sameDataType.Key;
            var listed = sameDataType.Select(task => task.Task).ToHashSet();
            var others = process
                .SigningTasks.Where(task =>
                    task.SigneeStatesDataType == dataType.Id
                    || (task.SignatureDataType == dataType.Id && !listed.Contains(task))
                )
                .Select(task => $"'{task.Id}'")
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (others.Count == 0)
                continue;

            foreach (var task in sameDataType)
            {
                task.LeftBecause =
                    $"the data type '{dataType.Id}' has no taskIds, and signing task(s) {string.Join(", ", others)} "
                    + "use it as well: taskIds would have to list them too, and the minCount would then apply in them";
                task.FixInstead = _ =>
                    $"If the same minCount is right in task(s) {string.Join(", ", others)} too, list them and the "
                    + $"task in the taskIds of the data type '{dataType.Id}'"
                    + (task.NeedsMinCount ? ", and set its minCount. " : ". ")
                    + "If not, give the task a signature data type of its own, which lists the task in its taskIds "
                    + $"and has the minCount. {NeitherWithOwnValidator}";
            }
        }

        // A minCount applies in every task the data type's taskIds list, and in every signing task that runs the
        // signing validator on the data type. It is set only when the upgrade changes all of them.
        foreach (
            var sameDataType in unsigned
                .Where(task => task.LeftBecause is null && task.NeedsMinCount)
                .GroupBy(t => t.Signatures)
        )
        {
            var dataType = sameDataType.Key;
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

            var otherTasks = string.Join(", ", others.Select(other => $"'{other}'"));
            foreach (var task in sameDataType)
            {
                task.LeftBecause =
                    $"a minCount on the data type '{dataType.Id}' would apply in task(s) {otherTasks} as well";
                task.FixInstead = fix =>
                    $"If the same minCount is right in task(s) {otherTasks} too, {char.ToLowerInvariant(fix[0])}"
                    + $"{fix[1..]}. If not, first give the task a signature data type of its own, which lists the "
                    + $"task in its taskIds, and set the minCount on that one instead. {NeitherWithOwnValidator}";
            }
        }

        string? updatedProcess = null;
        var withoutValidator = unsigned
            .Where(task => task is { LeftBecause: null, AddsValidator: true })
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

        foreach (var sameDataType in listing.Where(tasks => tasks.All(task => task.LeftBecause is null)))
        {
            var dataType = sameDataType.Key;
            var taskIds = $"[{string.Join(", ", sameDataType.Select(task => JsonString(task.Task.Id)))}]";
            if (dataType.TaskIdsProperty is { } property)
                edits.Add(new Edit(property.ValueStart, property.ValueEnd, taskIds));
            else
                dataType.Added.Add(("taskIds", taskIds));
            foreach (var task in sameDataType)
                task.TaskIdsSet = taskIds;
        }

        var setsMinCount = unsigned
            .Where(task => task.LeftBecause is null && task.NeedsMinCount)
            .Select(task => task.Signatures)
            .Distinct();
        foreach (var dataType in setsMinCount)
        {
            dataType.MinCountSet = true;
            if (dataType.MinCountProperty is { } minCount)
                edits.Add(new Edit(minCount.ValueStart, minCount.ValueEnd, "1"));
            else
                dataType.Added.Add(("minCount", "1"));
        }

        return updatedProcess;
    }

    /// <summary>
    /// What the upgrade did to make the task require a signature. A to-do when it turned the signing validator on
    /// for the signees of a signee provider, since an app may have a rule of its own for them, and when a
    /// <c>maxCount</c> comes to apply in the task.
    /// </summary>
    private static UpgradeFinding DescribeRequired(Unenforced task, List<SigningTask> signingTasks)
    {
        var done = new List<string>();
        if (task.AddsValidator)
        {
            done.Add(
                "added <altinn:runDefaultValidator>true</altinn:runDefaultValidator> to its "
                    + $"<altinn:signatureConfig> in {ProcessPath}"
            );
        }

        var set = new List<string>();
        if (task.TaskIdsSet is { } taskIds)
            set.Add($"taskIds to {taskIds}");
        if (task.NeedsMinCount)
            set.Add("minCount to 1");
        if (set.Count > 0)
            done.Add($"set {string.Join(" and ", set)} on data type '{task.Signatures.Id}' in {MetadataPath}");

        var changes = string.Join(" and ", done);
        if (task.AddsValidator)
        {
            // Without the validator, the minCount applies in the task only through the data type's taskIds.
            var withoutValidator = "set <altinn:runDefaultValidator> to false";
            if (task.Signatures.TaskIds?.Contains(task.Task.Id) is not true)
            {
                withoutValidator +=
                    $", and list the task in the taskIds of the data type '{task.Signatures.Id}', so that its "
                    + "minCount still requires a signature in the task. A data type's minCount and maxCount apply in "
                    + "the tasks that its taskIds lists, and its data can change in those tasks only";
                var signThereToo = signingTasks
                    .Where(other =>
                        other != task.Task && other.ListsSign && other.SignatureDataType == task.Signatures.Id
                    )
                    .Select(other => $"'{other.Id}'")
                    .ToList();
                if (signThereToo.Count > 0)
                {
                    withoutValidator +=
                        $". Signing task(s) {string.Join(", ", signThereToo)} keep signatures in the data type as "
                        + "well: list them too if the same minCount is right in them, and if not, give the task a "
                        + "signature data type of its own instead, which lists the task in its taskIds and has the "
                        + "minCount";
                }
            }

            return Finding(
                UpgradeFindingKind.Manual,
                "checkValidator",
                $"Check signing task '{task.Task.Id}': it now requires a signature from every signee that its "
                    + $"signee provider names, and at least one signature, before the instance can move on. The "
                    + $"upgrade {changes}. The validator this turns on also requires each signature to carry a "
                    + "national identity number or an organisation number. If a validator of the app's own lets "
                    + "the task end with fewer signatures, such as some of the signees or without an optional "
                    + $"signee, or a signee signs without either number, {withoutValidator}."
            );
        }

        var requires = task.Task.HasSignees
            ? "at least one signature, also when its signee provider names no signees,"
            : "a signature";
        var gives = new StringBuilder();
        if (task.TaskIdsSet is not null)
        {
            gives.Append(
                " A data type's minCount and maxCount apply in the tasks that its taskIds lists, and its data can "
                    + "change in those tasks only."
            );
        }

        gives.Append(" Change it back if an instance is meant to leave the task unsigned.");

        // A limit that did not apply in the task before is one the app may not keep to.
        var limit = task.TaskIdsSet is not null && task.Signatures.MaxCount is > 0 and var maxCount ? maxCount : 0;
        if (limit > 0)
        {
            gives.Append(
                CultureInfo.InvariantCulture,
                $" The data type has a maxCount of {limit}, so the task now takes no more than {limit} "
                    + $"signature(s): raise maxCount if more are to sign in the task."
            );
        }

        return limit > 0
            ? Finding(
                UpgradeFindingKind.Manual,
                "checkRequiredSignature",
                $"Check signing task '{task.Task.Id}': it now requires {requires} before the instance can move "
                    + $"on. The upgrade {changes}.{gives}"
            )
            : Finding(
                UpgradeFindingKind.Warning,
                "requiredSignature",
                $"Signing task '{task.Task.Id}' now requires {requires} before the instance can move on: the "
                    + $"upgrade {changes}.{gives}"
            );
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

            // A legacy spelling that lists nothing is still the one to set when it is the only one: a second
            // spelling beside it would leave the rename step two lists to choose between.
            var setsLegacy = legacyApplies || dataType.Contributors is null;
            if (setsLegacy && dataType.LegacyContributors is { } legacy)
            {
                edits.Add(ReplaceList(json, legacy));
                set.Add(LegacyContributorsName);
                legacyApplies = true;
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
    /// Why nothing requires a signature in the task and what would, or null when something does. A signature is
    /// required when the signature data type has a <c>minCount</c> above 0 that applies in the task: the default
    /// validation applies it in the tasks that the data type's <c>taskIds</c> lists, and the signing validator,
    /// which runs only with <c>runDefaultValidator</c>, in its own task. A configuration the app cannot read is
    /// left to the build checks that report it.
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

        if (RequiresSignature(task, dataTypes))
            return null;

        return new Unenforced(
            task,
            signatureDataType,
            AddsValidator: task.HasSignees && !runDefaultValidator,
            NeedsMinCount: minCount <= 0,
            NeedsListing: !task.HasSignees
                && !runDefaultValidator
                && signatureDataType.TaskIds?.Contains(task.Id) is not true
        );
    }

    /// <summary>
    /// Whether the signature data type has a <c>minCount</c> above 0 that applies in the task, in a configuration
    /// the app can read.
    /// </summary>
    private static bool RequiresSignature(SigningTask task, List<DataType> dataTypes) =>
        task is { SignatureDataType: { } signatureDataTypeId, RunDefaultValidator: { } runDefaultValidator }
        && dataTypes.Find(dataType => dataType.Id == signatureDataTypeId) is { MinCount: { } minCount }
        && (
            (runDefaultValidator && minCount > 0)
            || dataTypes.Exists(dataType =>
                dataType.Id == signatureDataTypeId
                && dataType.MinCount > 0
                && dataType.TaskIds?.Contains(task.Id) is true
            )
        );

    /// <summary>
    /// The tasks of the first process, the <c>task</c> and <c>serviceTask</c> elements directly in it, and those
    /// of them that have a signature configuration, in document order: the ones whose task type is exactly
    /// <c>signing</c>, and the others.
    /// </summary>
    private static ProcessContent ReadProcess(string text)
    {
        var doc = XDocument.Parse(text, LoadOptions.SetLineInfo);
        var process =
            doc.Root is { } definitions && definitions.Name == _bpmnNs + "definitions"
                ? definitions.Element(_bpmnNs + "process")
                : null;
        var content = new ProcessContent(
            doc,
            [],
            [],
            new HashSet<string>(StringComparer.Ordinal),
            new ProcessGraph(process)
        );
        var candidates =
            process?.Elements().Where(e => e.Name == _bpmnNs + "task" || e.Name == _bpmnNs + "serviceTask") ?? [];
        foreach (var task in candidates)
        {
            if (task.Attribute("id")?.Value is not { Length: > 0 } taskId)
                continue;

            content.TaskIds.Add(taskId);
            if (
                task.Element(_bpmnNs + "extensionElements")?.Element(_altinnNs + "taskExtension") is not { } extension
                || extension.Element(_altinnNs + "signatureConfig") is not { } config
            )
            {
                continue;
            }

            if (extension.Element(_altinnNs + "taskType")?.Value != "signing")
            {
                content.OtherTasksWithSignatures.Add(
                    new OtherTask(taskId, config.Element(_altinnNs + "signatureDataType")?.Value)
                );
                continue;
            }

            var signeeStates = config.Element(_altinnNs + "signeeStatesDataTypeId");
            var actions = extension
                .Elements(_altinnNs + "actions")
                .Elements(_altinnNs + "action")
                .Select(action => action.Value)
                .ToList();
            var validator = config.Element(_altinnNs + "runDefaultValidator");
            content.SigningTasks.Add(
                new SigningTask(
                    taskId,
                    config,
                    config.Element(_altinnNs + "signatureDataType")?.Value,
                    signeeStates?.Value,
                    ReadBoolean(validator),
                    HasValidatorElement: validator is not null,
                    // An empty signeeProviderId names no provider, and the app reads no signees back with an
                    // empty signeeStatesDataTypeId.
                    HasSignees: !string.IsNullOrEmpty(signeeStates?.Value)
                        && !string.IsNullOrEmpty(config.Element(_altinnNs + "signeeProviderId")?.Value),
                    // The app frontend offers signing only in a task that lists the action, matched exactly.
                    ListsSign: actions.Contains("sign")
                )
            );
        }

        return content;
    }

    /// <summary>
    /// The element's value as the app reads a <c>bool</c>: false when the element is absent, and null when the app
    /// cannot read the value, as with an empty element.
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
                    var start = (int)reader.TokenStartIndex;
                    var dataType = ReadDataType(ref reader);
                    (dataType.Start, dataType.End) = (start, (int)reader.BytesConsumed);
                    dataTypes.Add(dataType);
                    break;
            }
        }

        return dataTypes;
    }

    /// <summary>Reads the data type object the reader is on, leaving the reader on its end.</summary>
    private static DataType ReadDataType(ref Utf8JsonReader reader)
    {
        var dataType = new DataType();
        string? taskId = null;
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
                (dataType.MinCount, dataType.MinCountProperty) = (ReadCount(value), property);
            else if (IsProperty(name, "maxCount"))
                (dataType.MaxCount, dataType.MaxCountProperty) = (ReadCount(value), property);
            else if (IsProperty(name, "taskIds"))
                (dataType.TaskIds, dataType.TaskIdsProperty) = (property.Strings, property);
            else if (IsProperty(name, "taskId"))
                taskId = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }

        if (dataType.TaskIdsProperty is null && taskId is { Length: > 0 })
            dataType.TaskIds = [taskId];

        return dataType;
    }

    /// <summary>The count when the value is a whole number, otherwise null: the app cannot read it.</summary>
    private static int? ReadCount(JsonElement value) =>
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
        var (separator, colon) = Layout(json, last);
        return new Edit(
            last.ValueEnd,
            last.ValueEnd,
            string.Concat(properties.Select(property => $",{separator}\"{property.Name}\"{colon}{property.Value}"))
        );
    }

    private static UpgradeFinding Finding(
        UpgradeFindingKind kind,
        string action,
        string text,
        string path = AppPaths.Process
    ) => new($"signing.{action}", kind, text, [UpgradeEvidence.File(path)]);

    private static void Todo(
        this List<UpgradeFinding> findings,
        string action,
        string text,
        string path = AppPaths.Metadata
    ) => findings.Add(Finding(UpgradeFindingKind.Manual, action, text, path));

    private static void Warn(
        this List<UpgradeFinding> findings,
        string action,
        string text,
        string path = AppPaths.Metadata
    ) => findings.Add(Finding(UpgradeFindingKind.Warning, action, text, path));

    /// <summary>What is written before the name of <paramref name="property"/>, and between its name and value.</summary>
    private static (string Separator, string Colon) Layout(byte[] json, Property property)
    {
        var colon = Encoding.UTF8.GetString(json, property.NameEnd, property.ValueStart - property.NameEnd);
        return (WhitespaceBefore(json, property.NameStart), colon.Trim() == ":" ? colon : ": ");
    }

    private static string WhitespaceBefore(byte[] json, int position)
    {
        var start = position;
        while (start > 0 && IsWhitespace(json[start - 1]))
            start--;
        return Encoding.UTF8.GetString(json, start, position - start);
    }

    /// <summary>The value of <paramref name="property"/> as the file has it</summary>
    private static string Written(byte[] json, Property property) =>
        Encoding.UTF8.GetString(json, property.ValueStart, property.ValueEnd - property.ValueStart);

    private static string JsonString(string value) =>
        $"\"{JsonEncodedText.Encode(value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping)}\"";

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
    /// <param name="OtherTasksWithSignatures">The tasks of another type that have a signature configuration</param>
    /// <param name="TaskIds">The ids of every task, which a data type's <c>taskIds</c> can name</param>
    /// <param name="Graph">The nodes and sequence flows an instance moves through</param>
    private sealed record ProcessContent(
        XDocument Document,
        List<SigningTask> SigningTasks,
        List<OtherTask> OtherTasksWithSignatures,
        HashSet<string> TaskIds,
        ProcessGraph Graph
    );

    /// <summary>
    /// The process as the app moves an instance through it, read as ProcessGraph in Altinn.App.Analyzers reads it:
    /// the start events, tasks, service tasks, exclusive gateways and end events directly in the process are its
    /// nodes. From a gateway the app takes the sequence flows that the gateway lists in <c>outgoing</c>, from an
    /// end event none, and from any other node the flows whose <c>sourceRef</c> names it.
    /// </summary>
    private sealed class ProcessGraph
    {
        private static readonly string[] _nodeNames =
        [
            "startEvent",
            "task",
            "serviceTask",
            "exclusiveGateway",
            "endEvent",
        ];

        private readonly Dictionary<string, List<XElement>> _nodesById = new(StringComparer.Ordinal);
        private readonly List<XElement> _flows = [];
        private readonly HashSet<string> _fromStart = new(StringComparer.Ordinal);

        public ProcessGraph(XElement? process)
        {
            var pending = new Stack<string>();
            foreach (var element in process?.Elements() ?? [])
            {
                if (element.Name == _bpmnNs + "sequenceFlow")
                {
                    _flows.Add(element);
                }
                else if (
                    element.Name.Namespace == _bpmnNs
                    && _nodeNames.Contains(element.Name.LocalName)
                    && element.Attribute("id")?.Value is { Length: > 0 } id
                )
                {
                    if (!_nodesById.TryGetValue(id, out var nodes))
                        _nodesById[id] = nodes = [];
                    nodes.Add(element);
                    if (element.Name.LocalName == "startEvent" && _fromStart.Add(id))
                        pending.Push(id);
                }
            }

            Follow(_fromStart, pending, notThrough: null);
        }

        /// <summary>
        /// Whether an instance can reach the task, and can move on from it to <paramref name="laterId"/> once it has
        /// left the task in any way but by rejecting it: by every flow out of the task but one that a gateway right
        /// after it takes for <c>reject</c> alone.
        /// </summary>
        public bool IsEarlier(string taskId, string laterId)
        {
            if (taskId == laterId || !_fromStart.Contains(taskId))
                return false;

            var reached = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<string>();
            var gateways = new HashSet<XElement>();
            var leaving = new Stack<XElement>(FlowsFrom(taskId));
            while (leaving.TryPop(out var flow))
            {
                if (
                    flow.Attribute("targetRef")?.Value is not { } targetRef
                    || !_nodesById.TryGetValue(targetRef, out var targets)
                )
                {
                    continue;
                }

                foreach (var target in targets)
                {
                    if (target.Name.LocalName != "exclusiveGateway")
                    {
                        if (reached.Add(targetRef))
                            pending.Push(targetRef);
                    }
                    else if (gateways.Add(target))
                    {
                        // The gateway does not evaluate its default, so the default's condition rules nothing out.
                        var defaultId = target.Attribute("default")?.Value;
                        foreach (var listed in ListedFlows(target))
                        {
                            if (
                                (defaultId is { Length: > 0 } && listed.Attribute("id")?.Value == defaultId)
                                || listed.Element(_bpmnNs + "conditionExpression") is not { } condition
                                || !HoldsOnlyForReject(condition.Value)
                            )
                            {
                                leaving.Push(listed);
                            }
                        }
                    }
                }
            }

            Follow(reached, pending, notThrough: taskId);
            return reached.Contains(laterId);
        }

        /// <summary>
        /// Whether an instance can reach the task, and can move on from it to <paramref name="laterId"/> in any way.
        /// </summary>
        public bool LeadsTo(string taskId, string laterId)
        {
            if (taskId == laterId || !_fromStart.Contains(taskId))
                return false;

            var reached = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<string>([taskId]);
            Follow(reached, pending, notThrough: null);
            return reached.Contains(laterId);
        }

        private void Follow(HashSet<string> reached, Stack<string> pending, string? notThrough)
        {
            while (pending.TryPop(out var id))
            {
                if (id == notThrough || !_nodesById.TryGetValue(id, out var nodes))
                    continue;

                foreach (var node in nodes)
                {
                    var followed = node.Name.LocalName switch
                    {
                        "endEvent" => [],
                        "exclusiveGateway" => ListedFlows(node),
                        _ => FlowsFrom(id),
                    };
                    foreach (var flow in followed)
                    {
                        if (
                            flow.Attribute("targetRef")?.Value is { } targetRef
                            && _nodesById.ContainsKey(targetRef)
                            && reached.Add(targetRef)
                        )
                        {
                            pending.Push(targetRef);
                        }
                    }
                }
            }
        }

        private IEnumerable<XElement> FlowsFrom(string id) =>
            _flows.Where(flow => flow.Attribute("sourceRef")?.Value == id);

        private IEnumerable<XElement> ListedFlows(XElement gateway)
        {
            var listed = gateway.Elements(_bpmnNs + "outgoing").Select(outgoing => outgoing.Value).ToHashSet();
            return _flows.Where(flow => flow.Attribute("id")?.Value is { Length: > 0 } id && listed.Contains(id));
        }

        /// <summary>Whether the condition is <c>["equals", ["gatewayAction"], "reject"]</c>, in either order.</summary>
        private static bool HoldsOnlyForReject(string condition)
        {
            try
            {
                using var document = JsonDocument.Parse(condition);
                var items = document.RootElement;
                return items.ValueKind == JsonValueKind.Array
                    && items.GetArrayLength() == 3
                    && IsText(items[0], "equals", trimmed: true)
                    && (
                        (IsGatewayAction(items[1]) && IsText(items[2], "reject", trimmed: false))
                        || (IsGatewayAction(items[2]) && IsText(items[1], "reject", trimmed: false))
                    );
            }
            // A string that holds half a surrogate pair cannot be read.
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                return false;
            }

            static bool IsGatewayAction(JsonElement item) =>
                item.ValueKind == JsonValueKind.Array
                && item.GetArrayLength() == 1
                && IsText(item[0], "gatewayAction", trimmed: true);

            static bool IsText(JsonElement item, string text, bool trimmed) =>
                item.ValueKind == JsonValueKind.String
                && (trimmed ? item.GetString()?.Trim() : item.GetString()) == text;
        }
    }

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

    /// <summary>A task of another type than signing that has a signature configuration</summary>
    /// <param name="SignatureDataType">The id in <c>signatureDataType</c>, or null without the element</param>
    private sealed record OtherTask(string Id, string? SignatureDataType);

    /// <summary>A signing task in which nothing requires a signature</summary>
    /// <param name="Signatures">The data type the task keeps its signatures in</param>
    /// <param name="AddsValidator">
    /// Whether the task needs <c>runDefaultValidator</c>: it has a signee provider, and the validator does not run
    /// </param>
    /// <param name="NeedsMinCount">Whether the data type has no <c>minCount</c> above 0</param>
    /// <param name="NeedsListing">
    /// Whether a <c>minCount</c> would apply in the task only if the data type's <c>taskIds</c> listed it
    /// </param>
    private sealed record Unenforced(
        SigningTask Task,
        DataType Signatures,
        bool AddsValidator,
        bool NeedsMinCount,
        bool NeedsListing
    )
    {
        private const string Setting = "<altinn:runDefaultValidator> in the task's <altinn:signatureConfig>";

        public const string TurnValidatorOn = $"set {Setting} to true, which requires every signee to sign";

        /// <summary>What to do, from <see cref="Describe"/>'s fix, when the upgrade knows better than that alone</summary>
        public Func<string, string>? FixInstead { get; set; }

        /// <summary>
        /// Why nothing requires a signature in the task and what would, as the upgrade leaves the data type, or
        /// null when nothing is left to do.
        /// </summary>
        public (string Reason, string Fix)? Describe()
        {
            var signatures = $"the data type '{Signatures.Id}'";
            var needsMinCount = NeedsMinCount && !Signatures.MinCountSet;

            var fix = new List<string>();
            if (AddsValidator)
                fix.Add(TurnValidatorOn);
            if (needsMinCount)
            {
                fix.Add(
                    Task.HasSignees
                        ? $"set minCount on {signatures} to at least 1"
                        : $"set minCount on {signatures} to the number of signatures the task needs"
                );
            }

            if (NeedsListing)
                fix.Add("add the task to the data type's taskIds");
            if (fix.Count == 0)
                return null;

            var steps = string.Join(", and ", fix);
            return (
                needsMinCount
                    ? $"{signatures} has no minCount above 0"
                    : $"the minCount of {signatures} applies in a task only when the data type's taskIds lists the "
                        + $"task or {Setting} is true",
                char.ToUpperInvariant(steps[0]) + steps[1..]
            );
        }

        /// <summary>Why the upgrade leaves the task as it is, or null when it makes the task require a signature</summary>
        public string? LeftBecause { get; set; }

        /// <summary>The <c>taskIds</c> the upgrade sets on the data type, as written, or null when it sets none</summary>
        public string? TaskIdsSet { get; set; }
    }

    /// <summary>The two files with a signature data type of their own for the tasks the messages name</summary>
    /// <param name="Named">The data type that each of those tasks names in <c>signatureDataType</c> from then on</param>
    private sealed record Separated(
        string ProcessText,
        byte[] Json,
        List<UpgradeFinding> Messages,
        List<(string Task, string DataType)> Named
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

        public Property? MinCountProperty { get; set; }

        /// <summary>Whether the upgrade sets <c>minCount</c> to 1</summary>
        public bool MinCountSet { get; set; }

        /// <summary>0, which is no limit, when absent, and null when the app cannot read it</summary>
        public int? MaxCount { get; set; } = 0;

        public Property? MaxCountProperty { get; set; }

        /// <summary>The properties to add after the last one</summary>
        public List<(string Name, string Value)> Added { get; } = [];

        /// <summary>
        /// The entries of <c>taskIds</c>, or null when it is not a list. Without a <c>taskIds</c>, the task that
        /// <c>taskId</c> names, which the upgrade makes the <c>taskIds</c>, or null when there is none.
        /// </summary>
        public List<string?>? TaskIds { get; set; }

        public Property? TaskIdsProperty { get; set; }

        /// <summary>The position of the object's opening brace</summary>
        public int Start { get; set; }

        /// <summary>The position after the object's closing brace</summary>
        public int End { get; set; }

        /// <summary>The list the app uses: the legacy spelling when it lists anything, otherwise the current one</summary>
        public List<string?>? EffectiveContributors =>
            LegacyContributors is { Strings: { Count: > 0 } legacy } ? legacy : Contributors?.Strings;
    }
}
