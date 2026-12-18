using System.Globalization;
using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Gives the data types that a signing task keeps its signatures and signee states in what the v9 build requires of
/// them, and makes a signing task require a signature:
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
/// and one that shares its signature data type with an earlier signing task or with a task of another type, are
/// left to a person.
/// </item>
/// <item>
/// Each signing task needs a signature data type of its own. A signing task that does not list <c>sign</c> and
/// names the data type of a later signing task that does gets one, when the task shows the same with it.
/// </item>
/// </list>
/// </summary>
/// <remarks>
/// A task of another type that has a signature configuration keeps signatures too: the sign action stores one there
/// whatever the task's type. Its signature data type gets the same settings and the same grant, and nothing else
/// about the task is changed, since only a signing task keeps signee states and validates its signatures.
///
/// The conditions are those of the build checks, for every signing task, whether or not an instance can reach it.
/// Only a task an instance can reach counts as earlier than another. This runs after the data types have their v9
/// <c>taskIds</c> and <c>allowedContributors</c>.
/// </remarks>
internal sealed class SigningSetup : IMigration
{
    private const string AppOwned = "app:owned";
    private const string DefaultAction = "signature-access";
    private const string Signing = "signing";
    private const string Sign = "sign";

    private const string NotForSigning = "If no one signs in the task, a task type other than signing fits it.";

    private const string NeitherWithOwnValidator =
        "Neither is needed when a validator of the app's own requires the signatures.";

    private const string ValidatorSetting = "<altinn:runDefaultValidator> in the task's <altinn:signatureConfig>";

    private const string TurnValidatorOn = $"set {ValidatorSetting} to true, which requires every signee to sign";

    private const string WhyAppOwned =
        "v9 requires the data types a signing task keeps its signatures and signee states in to be app-owned, "
        + "which leaves writing them to the app.";

    private const string WhyActions =
        "v9 requires an action to read and to write the data types a signing task keeps its signatures and signee "
        + "states in, which keeps them to the app when the policy grants the action to the service owner only. The "
        + "app reads and writes them as the service owner.";

    public string Id => "app.signingSetup";
    public string Name => "Signing tasks";
    public string CleanMessage => "No signing task needs changes";

    public void Define(MigrationBuilder migration)
    {
        var process = migration.Edits(FormsAppFiles.Process);
        var metadata = migration.Edits(FormsAppFiles.Metadata);
        var policy = migration.Edits(FormsAppFiles.Policy);
        migration.Runs(run =>
        {
            if (run.Open(process) is not { } processFile || run.Open(metadata) is not { } metadataFile)
                return;

            new Setup(run, processFile, metadataFile, () => run.Open(policy)).Run();
        });
    }

    private sealed class Setup
    {
        private readonly MigrationRun _run;
        private readonly OpenFile<FormsProcessDocument> _process;
        private readonly OpenFile<FormsApplicationMetadataDocument> _metadata;
        private readonly Func<OpenFile<FormsPolicyDocument>?> _openPolicy;
        private readonly V9ProcessGraph _graph;
        private readonly V9ProcessWriter _writeProcess;
        private readonly V9ApplicationMetadataWriter _writeMetadata;
        private readonly V8ApplicationMetadataWriter _writeLegacyMetadata;
        private readonly List<SigningTask> _tasks = [];
        private readonly List<OtherTask> _others = [];
        private readonly List<DataType> _dataTypes = [];
        private readonly HashSet<string> _processTaskIds = new(StringComparer.Ordinal);

        // The ids of the data types the app can not be seen to read, which are left as they are.
        // The data types the step cannot read, each with what it could not read. Null for what the data types step
        // reports.
        private readonly Dictionary<string, AppFileProblem?> _unread = new(StringComparer.Ordinal);

        public Setup(
            MigrationRun run,
            OpenFile<FormsProcessDocument> process,
            OpenFile<FormsApplicationMetadataDocument> metadata,
            Func<OpenFile<FormsPolicyDocument>?> openPolicy
        )
        {
            _run = run;
            _process = process;
            _metadata = metadata;
            _openPolicy = openPolicy;
            _graph = new V9ProcessGraph(process.Document);
            _writeProcess = new V9ProcessWriter(process.Edit);
            _writeMetadata = new V9ApplicationMetadataWriter(metadata.Edit);
            _writeLegacyMetadata = new V8ApplicationMetadataWriter(metadata.Edit);
        }

        public void Run()
        {
            ReadTasks();
            if (_tasks.Count == 0 && _others.Count == 0)
                return;

            ReadDataTypes();
            SeparateSignatures();

            var signingDataTypes = _tasks
                .SelectMany(task => new[] { task.SignatureDataType, task.SigneeStatesDataType })
                .Concat(_others.Select(task => task.SignatureDataType))
                .OfType<string>()
                .Select(Find)
                .OfType<DataType>()
                .Distinct()
                .ToList();

            var changed = new HashSet<DataType>();
            foreach (var dataType in signingDataTypes)
            {
                if (SetUp(dataType))
                    changed.Add(dataType);
            }

            var sharing = FindSharing();
            var unsigned = _tasks.Select(FindUnenforced).OfType<Unenforced>().ToList();
            var sharingWithOtherTasks = FindSharingWithOtherTasks(sharing);
            RequireSignatures(unsigned, sharing);

            var granted = GrantActions(signingDataTypes);

            foreach (var task in _others)
            {
                if (Find(task.SignatureDataType) is { } dataType && (granted || changed.Contains(dataType)))
                {
                    _run.Report(
                        Finding.Info(
                            "signing.otherTaskSignatures",
                            $"Task '{task.Id}' is not a signing task and has a <altinn:signatureConfig>, so the sign action stores signatures in the data type '{dataType.Id}' there too. The upgrade treats that data type as it does the signature data type of a signing task.",
                            [task.Where(_process)]
                        )
                    );
                }
            }

            foreach (var task in unsigned.Where(task => task.LeftBecause is null))
                DescribeRequired(task);

            // A task that shares its signature data type with an earlier one is told about that instead, whatever
            // the upgrade set on the data type for the earlier task.
            foreach (
                var task in unsigned.Where(task => task.LeftBecause is not null && !sharing.ContainsKey(task.Task))
            )
            {
                // Another task's minCount on the same data type leaves this one something else to do.
                if (task.Describe() is not var (reason, fix))
                    continue;

                _run.Report(
                    Finding.Manual(
                        "signing.requiresNoSignature",
                        $"Nothing in the configuration of signing task '{task.Task.Id}' requires a signature: {reason}. The upgrade does not change that, since {task.LeftBecause}. "
                            + (
                                task.FixInstead?.Invoke(fix)
                                ?? $"{fix}, unless a validator of the app's own requires the signatures."
                            ),
                        [task.Task.Where(_process)]
                    )
                );
            }

            foreach (var (task, earlier) in sharing)
            {
                _run.Report(
                    Finding.Manual(
                        "signing.sharedSignatureDataType",
                        $"Signing task '{task.Id}' names the data type '{task.SignatureDataType}' in <altinn:signatureDataType>, as signing task '{earlier.Id}' does, and the upgrade leaves it as it is. Each signing task needs a signature data type of its own, which lists the task in its taskIds and has a minCount of at least 1"
                            + (
                                task.ListsSign
                                    ? $", unless a validator of the app's own requires the signatures of '{task.Id}'."
                                    : $". '{task.Id}' does not list the sign action. {NotForSigning}"
                            ),
                        [task.Where(_process), earlier.Where(_process)]
                    )
                );
            }

            foreach (var (task, earlier) in sharingWithOtherTasks)
            {
                _run.Report(
                    Finding.Manual(
                        "signing.sharedSignatureDataType",
                        $"Signing task '{task.Id}' names the data type '{task.SignatureDataType}' in <altinn:signatureDataType>, as task '{earlier.Id}', of another type than signing, does, and the upgrade leaves it as it is. Each signing task needs a signature data type of its own, which lists the task in its taskIds and has a minCount of at least 1, unless a validator of the app's own requires the signatures of '{task.Id}'.",
                        [task.Where(_process), earlier.Where(_process)]
                    )
                );
            }

            ReportUnknownDataTypes();
        }

        // The tasks that have a signature configuration, in the order of the file: the signing tasks, and the others.
        private void ReadTasks()
        {
            var v9 = new V9ProcessParser(_process.Document);
            foreach (var element in _process.Document.Elements)
            {
                if (element is { LocalName: "task" or "serviceTask", Id: { Length: > 0 } id })
                    _processTaskIds.Add(id);
            }

            foreach (var entry in _process.Document.Tasks)
            {
                if (!v9.TryParse(entry, out var task, out _))
                    continue;

                if (!v9.TryParseSignatureConfig(entry, out var config, out var problem))
                {
                    _run.Report(Finding.Unreadable(_process.Path, problem));
                    continue;
                }

                if (config is null)
                    continue;

                if (task.TaskType != Signing)
                {
                    _others.Add(new OtherTask(entry, task.Id, config.SignatureDataType));
                    continue;
                }

                _tasks.Add(
                    new SigningTask(entry, task.Id)
                    {
                        SignatureDataType = config.SignatureDataType,
                        SigneeStatesDataType = config.SigneeStatesDataType,
                        RunDefaultValidator = config.RunDefaultValidator,
                        HasValidatorElement = config.WritesRunDefaultValidator,
                        // The app reads no signees back without a data type for their states.
                        HasSignees = config is { HasSigneeProvider: true, SigneeStatesDataType: not null },
                        // The app frontend offers signing only in a task that lists the action, matched exactly.
                        ListsSign = v9.Actions(entry).Contains(Sign, StringComparer.Ordinal),
                    }
                );
            }
        }

        // The app uses the first data type with an id.
        private void ReadDataTypes()
        {
            var v8 = new V8ApplicationMetadataParser(_metadata.Document);
            var v9 = new V9ApplicationMetadataParser(_metadata.Document);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in _metadata.Document.DataTypes)
            {
                if (!v9.TryParse(entry, out var read, out _))
                    continue;
                if (!ids.Add(read.Id))
                    continue;
                if (!v8.TryParse(entry, out var legacy, out _))
                {
                    _unread.Add(read.Id, null);
                    continue;
                }

                if (!v9.TryParseAccess(entry, out var access, out var problem))
                {
                    _unread.Add(read.Id, problem);
                    continue;
                }

                // The app uses the list v8 reads when that one lists anyone.
                var contributors = legacy.AllowedContributors is { Count: > 0 } listed
                    ? listed
                    : read.AllowedContributors;
                _dataTypes.Add(
                    new DataType(read.Id)
                    {
                        Entry = entry,
                        TaskIds = read.TaskIds,
                        IsAppOwned = contributors is [AppOwned],
                        MinCount = access.MinCount,
                        MaxCount = access.MaxCount,
                        ReadAction = access.ActionRequiredToRead,
                        WriteAction = access.ActionRequiredToWrite,
                    }
                );
            }
        }

        private DataType? Find(string? id) => id is null ? null : _dataTypes.Find(dataType => dataType.Id == id);

        /// <summary>
        /// Gives a signing task that does not list <c>sign</c> a signature data type of its own when it names the
        /// data type of a signing task that lists <c>sign</c> and that it is earlier than: a data type added after
        /// the ones the app has, which the task's <c>signatureDataType</c> then names. Only when no task with the
        /// same data type is earlier than the task, so that the task shows the same with a data type of its own,
        /// and only when no task of another type keeps signatures in the shared data type. The task is still left
        /// to a person, since it cannot require a signature that no one can make.
        /// </summary>
        private void SeparateSignatures()
        {
            // An id that the process names is taken too, also when no data type has it: a data type added under it
            // would become the one that is named there.
            var taken = _dataTypes
                .Select(dataType => dataType.Id)
                .Concat(_unread.Keys)
                .Concat(_process.Document.ExtensionValues())
                .ToHashSet(StringComparer.Ordinal);
            var sharedTypes = _tasks
                .Where(task => task.SignatureDataType is not null)
                .GroupBy(task => task.SignatureDataType, StringComparer.Ordinal)
                .Where(tasks => tasks.Count() > 1)
                .ToList();
            foreach (var sameDataType in sharedTypes)
            {
                // With a data type of its own, a task no longer shows the signatures a task of another type keeps
                // in the shared one.
                if (
                    _others.Exists(other => other.SignatureDataType == sameDataType.Key)
                    || Find(sameDataType.Key) is not { } shared
                )
                {
                    continue;
                }

                // A task that got a data type of its own no longer counts for the ones that are left.
                var left = sameDataType.ToList();
                SigningTask? Next() =>
                    left.Find(task =>
                        !task.ListsSign
                        && left.TrueForAll(other => !_graph.LeadsToUnlessRejected(other.Id, task.Id))
                        && left.Exists(other => other.ListsSign && _graph.LeadsToUnlessRejected(task.Id, other.Id))
                    );

                while (Next() is { } task)
                {
                    left.Remove(task);
                    var signs = left.Find(other => other.ListsSign && _graph.LeadsToUnlessRejected(task.Id, other.Id));
                    if (signs is null)
                        continue;

                    var ownId = $"{shared.Id}-{task.Id}";
                    var number = 1;
                    while (!taken.Add(ownId))
                        ownId = $"{shared.Id}-{task.Id}-{++number}";

                    var toRead = shared.ReadAction ?? DefaultAction;
                    var toWrite = shared.WriteAction ?? DefaultAction;
                    _writeProcess.SetSignatureDataType(task.Entry, ownId);
                    _writeMetadata.AddAppOwnedDataType(ownId, [task.Id], toRead, toWrite, shared.MaxCount);
                    task.SignatureDataType = ownId;
                    _dataTypes.Add(
                        new DataType(ownId)
                        {
                            TaskIds = [task.Id],
                            IsAppOwned = true,
                            MaxCount = shared.MaxCount,
                            ReadAction = toRead,
                            WriteAction = toWrite,
                        }
                    );

                    _run.Report(
                        Finding.Changed(
                            "signing.separatedSignatureDataType",
                            $"Signing task '{task.Id}' named the data type '{shared.Id}' in <altinn:signatureDataType>, as signing task '{signs.Id}' does, and each signing task needs a signature data type of its own. The upgrade gave '{task.Id}' one: it added the data type '{ownId}' to {_metadata.Path}, with the settings of '{shared.Id}', and named it in <altinn:signatureDataType> of the task in {_process.Path}.",
                            [task.Where(_process), new Evidence(_metadata.Path, 0, ownId)]
                        )
                    );
                }
            }
        }

        // Makes a data type app-owned and makes it require an action to read and to write. A setting the data type
        // already has is left as written. Says whether anything was changed.
        private bool SetUp(DataType dataType)
        {
            if (dataType.Entry is not { } entry)
                return false;

            var where = new Evidence(_metadata.Path, entry.Range.Start.Line, dataType.Id);
            var changed = false;
            if (!dataType.IsAppOwned)
            {
                var removed = _writeLegacyMetadata.RemoveAllowedContributors(entry);
                _writeMetadata.SetAllowedContributors(entry, [AppOwned]);
                dataType.IsAppOwned = true;
                changed = true;
                _run.Report(
                    Finding.Changed(
                        "signing.madeAppOwned",
                        $"Set allowedContributors to [\"{AppOwned}\"] on data type '{dataType.Id}' in {_metadata.Path}{(removed ? ", and removed its allowedContributers" : "")}. {WhyAppOwned}",
                        [where]
                    )
                );
            }

            var set = new List<string>();
            if (dataType.ReadAction is null)
            {
                _writeMetadata.SetActionRequiredToRead(entry, DefaultAction);
                dataType.ReadAction = DefaultAction;
                set.Add("actionRequiredToRead");
            }

            if (dataType.WriteAction is null)
            {
                _writeMetadata.SetActionRequiredToWrite(entry, DefaultAction);
                dataType.WriteAction = DefaultAction;
                set.Add("actionRequiredToWrite");
            }

            if (set.Count > 0)
            {
                changed = true;
                _run.Report(
                    Finding.Changed(
                        "signing.requiredActions",
                        $"Set {string.Join(" and ", set)} to \"{DefaultAction}\" on data type '{dataType.Id}' in {_metadata.Path}. {WhyActions}",
                        [where]
                    )
                );
            }

            return changed;
        }

        /// <summary>
        /// The signing tasks that name the signature data type of an earlier signing task, each with the first such
        /// task. Each signing task needs a signature data type of its own. A task is earlier when an instance can
        /// reach it, and can move on from it to the other without rejecting it, since abandoning a signing task
        /// removes its signatures.
        /// </summary>
        private Dictionary<SigningTask, SigningTask> FindSharing()
        {
            var sharing = new Dictionary<SigningTask, SigningTask>();
            var sharedTypes = _tasks
                .Where(task => Find(task.SignatureDataType) is not null)
                .GroupBy(task => task.SignatureDataType, StringComparer.Ordinal)
                .Where(tasks => tasks.Count() > 1);
            foreach (var sameDataType in sharedTypes)
            {
                foreach (var earlier in sameDataType)
                {
                    foreach (var task in sameDataType)
                    {
                        if (_graph.LeadsToUnlessRejected(earlier.Id, task.Id))
                            sharing.TryAdd(task, earlier);
                    }
                }
            }

            return sharing;
        }

        /// <summary>
        /// The signing tasks that require a signature and name the signature data type of an earlier task of
        /// another type, each with the first such task. A task of another type keeps its signatures however an
        /// instance leaves it, so it is earlier whenever an instance can reach it and move on from it to the signing
        /// task, and it has signatures in the data type unless the data type's <c>taskIds</c> leaves it out. A
        /// signing task that requires no signature, or is in <paramref name="sharing"/>, is told already.
        /// </summary>
        private List<(SigningTask Task, OtherTask Earlier)> FindSharingWithOtherTasks(
            Dictionary<SigningTask, SigningTask> sharing
        )
        {
            var sharingWithOtherTasks = new List<(SigningTask Task, OtherTask Earlier)>();
            foreach (var task in _tasks)
            {
                if (
                    sharing.ContainsKey(task)
                    || !RequiresSignature(task)
                    || Find(task.SignatureDataType) is not { } kept
                )
                    continue;

                var earlier = _others.Find(other =>
                    other.SignatureDataType == kept.Id
                    && (kept.TaskIds is not { Count: > 0 } taskIds || taskIds.Contains(other.Id))
                    && _graph.LeadsTo(other.Id, task.Id)
                );
                if (earlier is not null)
                    sharingWithOtherTasks.Add((task, earlier));
            }

            return sharingWithOtherTasks;
        }

        /// <summary>
        /// Why nothing requires a signature in the task and what would, or null when something does. A signature is
        /// required when the signature data type has a <c>minCount</c> above 0 that applies in the task: the default
        /// validation applies it in the tasks that the data type's <c>taskIds</c> lists, and the signing validator,
        /// which runs only with <c>runDefaultValidator</c>, in its own task.
        /// </summary>
        private Unenforced? FindUnenforced(SigningTask task)
        {
            if (Find(task.SignatureDataType) is not { } signatures || RequiresSignature(task))
                return null;

            return new Unenforced(
                task,
                signatures,
                AddsValidator: task.HasSignees && !task.RunDefaultValidator,
                NeedsMinCount: signatures.MinCount <= 0,
                NeedsListing: !task.HasSignees
                    && !task.RunDefaultValidator
                    && signatures.TaskIds?.Contains(task.Id) is not true
            );
        }

        // Whether the signature data type has a minCount above 0 that applies in the task.
        private bool RequiresSignature(SigningTask task) =>
            Find(task.SignatureDataType) is { MinCount: > 0 } signatures
            && (task.RunDefaultValidator || signatures.TaskIds?.Contains(task.Id) is true);

        /// <summary>
        /// Decides, for each task that requires no signature, whether the upgrade makes it require one, and makes
        /// the changes that do.
        /// </summary>
        private void RequireSignatures(List<Unenforced> unsigned, Dictionary<SigningTask, SigningTask> sharing)
        {
            foreach (var task in unsigned)
            {
                if (sharing.TryGetValue(task.Task, out var earlier))
                {
                    task.LeftBecause = $"signing task '{earlier.Id}' names the same signature data type";
                }
                else if (!task.Task.ListsSign)
                {
                    // An instance can leave a signing task by a plain next as well, which the task's validation
                    // applies to.
                    task.LeftBecause =
                        "the task does not list the sign action, so requiring a signature would leave no way to "
                        + "complete it";
                    task.FixInstead = fix =>
                        $"If the task is for signing, list the sign action in it, and {char.ToLowerInvariant(fix[0])}{fix[1..]}. {NotForSigning}";
                }
                else if (task.Task is { HasValidatorElement: true, RunDefaultValidator: false })
                {
                    task.LeftBecause = "<altinn:runDefaultValidator> is written out as false";
                }
                else if (
                    _others
                        .Where(other => other.SignatureDataType == task.Signatures.Id)
                        .Select(other => $"'{other.Id}'")
                        .ToList() is
                    { Count: > 0 } others
                )
                {
                    // A taskIds for the signing task alone would end signing in the other task, and the signatures
                    // made there count for a minCount here.
                    task.LeftBecause =
                        $"task(s) {string.Join(", ", others)}, of another type than signing, keep signatures in the data type '{task.Signatures.Id}' as well";
                    task.FixInstead = _ =>
                        "Give the signing task a signature data type of its own, which lists the task in its taskIds "
                        + "and has a minCount of the number of signatures the task needs, unless a validator of the "
                        + "app's own requires the signatures.";
                }
                else if (task.Signatures.TaskIds is { Count: > 0 } listed && !listed.Contains(task.Task.Id))
                {
                    var listedTasks = string.Join(", ", listed.Select(id => $"'{id}'"));
                    task.LeftBecause =
                        $"the taskIds of the data type '{task.Signatures.Id}' do not list the task, and list {listedTasks}, where a minCount on the data type applies";

                    // The signing validator requires signatures that the task can only keep in a data type that
                    // lists it, so the data type comes first. The minCount goes on the data type the task ends up
                    // with.
                    task.FixInstead = task.AddsValidator
                        ? _ =>
                            "A data type's data can change only in the tasks that its taskIds lists. Give the task a "
                            + "signature data type of its own, which lists the task in its taskIds and has a minCount "
                            + $"of at least 1. Or, if no other task uses the data type '{task.Signatures.Id}', replace "
                            + "what its taskIds list with the task"
                            + (task.NeedsMinCount ? ", and set its minCount to at least 1. " : ". ")
                            + $"Then {TurnValidatorOn}, unless a validator of the app's own requires the signatures."
                        : _ =>
                            "Give the task a signature data type of its own, which lists the task in its taskIds and "
                            + "has a minCount of the number of signatures the task needs. Or, if no other task uses "
                            + $"the data type '{task.Signatures.Id}', replace what its taskIds list with the task, and "
                            + "set its minCount, unless a validator of the app's own requires the signatures.";
                }
            }

            // The data of a data type with taskIds can change in those tasks only, and its minCount applies in each
            // of them. So a data type gets taskIds only when every signing task that uses it gets its signatures
            // required through them.
            var listing = unsigned
                .Where(task => task.LeftBecause is null && task.NeedsListing)
                .GroupBy(task => task.Signatures)
                .ToList();
            foreach (var sameDataType in listing)
            {
                var dataType = sameDataType.Key;
                var listed = sameDataType.Select(task => task.Task).ToHashSet();
                var others = _tasks
                    .Where(task =>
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
                        $"the data type '{dataType.Id}' has no taskIds, and signing task(s) {string.Join(", ", others)} use it as well: taskIds would have to list them too, and the minCount would then apply in them";
                    task.FixInstead = _ =>
                        $"If the same minCount is right in task(s) {string.Join(", ", others)} too, list them and the task in the taskIds of the data type '{dataType.Id}'"
                        + (task.NeedsMinCount ? ", and set its minCount. " : ". ")
                        + $"If not, give the task a signature data type of its own, which lists the task in its taskIds and has the minCount. {NeitherWithOwnValidator}";
                }
            }

            // A minCount applies in every task the data type's taskIds list, and in every signing task that runs the
            // signing validator on the data type. It is set only when the upgrade changes all of them.
            var counting = unsigned
                .Where(task => task.LeftBecause is null && task.NeedsMinCount)
                .GroupBy(task => task.Signatures)
                .ToList();
            foreach (var sameDataType in counting)
            {
                var dataType = sameDataType.Key;
                var changed = unsigned
                    .Where(task => task.LeftBecause is null && task.Signatures == dataType)
                    .Select(task => task.Task.Id)
                    .ToHashSet(StringComparer.Ordinal);
                var others = (dataType.TaskIds ?? [])
                    .Where(_processTaskIds.Contains)
                    .Concat(
                        _tasks
                            .Where(task => task.SignatureDataType == dataType.Id && task.RunDefaultValidator)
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
                        $"If the same minCount is right in task(s) {otherTasks} too, {char.ToLowerInvariant(fix[0])}{fix[1..]}. If not, first give the task a signature data type of its own, which lists the task in its taskIds, and set the minCount on that one instead. {NeitherWithOwnValidator}";
                }
            }

            foreach (var task in unsigned.Where(task => task is { LeftBecause: null, AddsValidator: true }))
                _writeProcess.SetRunDefaultValidator(task.Task.Entry);

            foreach (var sameDataType in listing.Where(tasks => tasks.All(task => task.LeftBecause is null)))
            {
                var dataType = sameDataType.Key;
                ValueList<string> taskIds = [.. sameDataType.Select(task => task.Task.Id)];
                if (dataType.Entry is { } entry)
                    _writeMetadata.SetTaskIds(entry, taskIds);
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
                if (dataType.Entry is { } entry)
                    _writeMetadata.SetMinCount(entry, 1);
            }
        }

        /// <summary>
        /// Says what the upgrade did to make the task require a signature. A person is asked to check the task when
        /// the upgrade turned the signing validator on for the signees of a signee provider, since an app may have
        /// a rule of its own for them, and when a <c>maxCount</c> comes to apply in the task.
        /// </summary>
        private void DescribeRequired(Unenforced task)
        {
            var id = task.Task.Id;
            var dataType = task.Signatures;
            var where = new List<Evidence> { task.Task.Where(_process) };
            if (dataType.Entry is { } entry)
                where.Add(new Evidence(_metadata.Path, entry.Range.Start.Line, dataType.Id));

            var done = new List<string>();
            if (task.AddsValidator)
            {
                done.Add(
                    $"added <altinn:runDefaultValidator>true</altinn:runDefaultValidator> to its <altinn:signatureConfig> in {_process.Path}"
                );
            }

            var set = new List<string>();
            if (task.TaskIdsSet is { } taskIds)
                set.Add($"taskIds to [{string.Join(", ", taskIds.Select(listed => $"\"{listed}\""))}]");
            if (task.NeedsMinCount)
                set.Add("minCount to 1");
            if (set.Count > 0)
                done.Add($"set {string.Join(" and ", set)} on data type '{dataType.Id}' in {_metadata.Path}");

            var changes = string.Join(" and ", done);
            if (task.AddsValidator)
            {
                _run.Report(
                    Finding.Changed(
                        "signing.requiredSignature",
                        $"Signing task '{id}' now requires a signature from every signee that its signee provider names, and at least one signature, before the instance can move on: the upgrade {changes}.",
                        [.. where]
                    )
                );

                // Without the validator, the minCount applies in the task only through the data type's taskIds.
                var withoutValidator = "set <altinn:runDefaultValidator> to false";
                if (dataType.TaskIds?.Contains(id) is not true)
                {
                    withoutValidator +=
                        $", and list the task in the taskIds of the data type '{dataType.Id}', so that its minCount still requires a signature in the task. A data type's minCount and maxCount apply in the tasks that its taskIds lists, and its data can change in those tasks only";
                    var signThereToo = _tasks
                        .Where(other => other != task.Task && other.ListsSign && other.SignatureDataType == dataType.Id)
                        .Select(other => $"'{other.Id}'")
                        .ToList();
                    if (signThereToo.Count > 0)
                    {
                        withoutValidator +=
                            $". Signing task(s) {string.Join(", ", signThereToo)} keep signatures in the data type as well: list them too if the same minCount is right in them, and if not, give the task a signature data type of its own instead, which lists the task in its taskIds and has the minCount";
                    }
                }

                _run.Report(
                    Finding.Manual(
                        "signing.checkValidator",
                        $"Check signing task '{id}', which now requires a signature from every signee that its signee provider names. The validator this turns on also requires each signature to carry a national identity number or an organisation number. If a validator of the app's own lets the task end with fewer signatures, such as some of the signees or without an optional signee, or a signee signs without either number, {withoutValidator}.",
                        [.. where]
                    )
                );
                return;
            }

            var requires = task.Task.HasSignees
                ? "at least one signature, also when its signee provider names no signees,"
                : "a signature";
            var gives = task.TaskIdsSet is not null
                ? " A data type's minCount and maxCount apply in the tasks that its taskIds lists, and its data can change in those tasks only."
                : "";
            _run.Report(
                Finding.Changed(
                    "signing.requiredSignature",
                    $"Signing task '{id}' now requires {requires} before the instance can move on: the upgrade {changes}.{gives} Change it back if an instance is meant to leave the task unsigned.",
                    [.. where],
                    needsReview: true
                )
            );

            // A limit that did not apply in the task before is one the app may not keep to.
            if (task.TaskIdsSet is not null && dataType.MaxCount > 0)
            {
                var limit = dataType.MaxCount.ToString(CultureInfo.InvariantCulture);
                _run.Report(
                    Finding.Manual(
                        "signing.checkRequiredSignature",
                        $"Check signing task '{id}': the data type '{dataType.Id}' has a maxCount of {limit}, which now applies in the task, so the task takes no more than {limit} signature(s). Raise maxCount if more are to sign in the task.",
                        [.. where]
                    )
                );
            }
        }

        // Makes the policy grant the service owner every action the data types name, in any task, and says which
        // rules can grant one of them to others. Says whether the policy was changed.
        private bool GrantActions(List<DataType> signingDataTypes)
        {
            var required = signingDataTypes
                .SelectMany(dataType =>
                    new[]
                    {
                        (Action: dataType.ReadAction ?? DefaultAction, ToRead: true),
                        (Action: dataType.WriteAction ?? DefaultAction, ToRead: false),
                    }
                )
                .GroupBy(use => use.Action, StringComparer.Ordinal)
                .Select(uses =>
                    (Action: uses.Key, ToRead: uses.Any(use => use.ToRead), ToWrite: uses.Any(use => !use.ToRead))
                )
                .ToList();
            if (required.Count == 0)
                return false;

            var listed = string.Join(", ", required.Select(use => use.Action));
            if (_openPolicy() is not { } file)
            {
                _run.Report(
                    Finding.Manual(
                        "signing.missingOwnerPolicy",
                        $"The app has no {AppPaths.Policy}, so the service owner was not granted the action(s) [{listed}]. Grant them to the service owner in the policy: the data types a signing task keeps its signatures and signee states in require them, and the app reads and writes those data types as the service owner.",
                        [new Evidence(AppPath.Parse(AppPaths.Policy))]
                    )
                );
                return false;
            }

            var rules = PolicyRules.Parsed(file.Document);
            V9Application? application = null;
            if (new V9ApplicationMetadataParser(_metadata.Document).TryParseApplication(out var parsed, out _))
                application = parsed;
            var (org, app) = ServiceOwnerPolicy.OrgAndApp(rules, application);

            var denying = rules.Where(r => r.Rule.Effect == PolicyEffect.Deny).ToList();
            if (denying.Count > 0)
            {
                _run.Report(
                    Finding.Manual(
                        "signing.verifyOwnerGrant",
                        $"{file.Path} has rules that deny, and the upgrade cannot tell what they take away. Check that the service owner {org} is granted the action(s) [{listed}] on {org}/{app} in any task, which the app needs to read and write the signatures and signee states of its signing tasks.",
                        [.. denying.Select(r => new Evidence(file.Path, r.Entry.Range.Start.Line, r.Rule.Id))]
                    )
                );
                ReportRulesThatCanGrantOthers();
                return false;
            }

            // The rule that is added matches an action whatever its case.
            var missing = required
                .Select(use => use.Action)
                .Where(action =>
                    !rules.Any(r => V9ServiceOwnerPolicy.Grants(r.Rule, org, app, action, endEvents: null))
                )
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (missing.Count > 0)
            {
                var actions = string.Join(", ", missing);
                var id = new FormsPolicyWriter(file.Edit).AddRule(
                    PolicyEffect.Permit,
                    $"Rule added by the v8 to v9 upgrade: grants the app owner {org} the action(s) {actions} on {org}/{app} in any process state. The data types a signing task keeps its signatures and signee states in require them, and the app reads and writes those data types as the service owner.",
                    [
                        [PolicyAllOf.Of(PolicyMatch.EqualIgnoringCase(PolicyAttributes.Org, org))],
                    ],
                    [
                        PolicyAllOf.Of(
                            PolicyMatch.Equal(PolicyAttributes.Org, org),
                            PolicyMatch.Equal(PolicyAttributes.App, app)
                        ),
                    ],
                    [
                        .. missing.Select(action =>
                            PolicyAllOf.Of(PolicyMatch.EqualIgnoringCase(PolicyAttributes.ActionId, action))
                        ),
                    ]
                );
                _run.Report(
                    Finding.Changed(
                        "signing.addedOwnerGrant",
                        $"Added rule {id} to {file.Path}, which grants the service owner {org} the action(s) [{actions}] on {org}/{app} in any task. The data types a signing task keeps its signatures and signee states in require these actions, and the app reads and writes them as the service owner. Check the new rule.",
                        [new Evidence(file.Path, 0, id)],
                        needsReview: true
                    )
                );
            }

            ReportRulesThatCanGrantOthers();
            return missing.Count > 0;

            void ReportRulesThatCanGrantOthers()
            {
                // Studio replaces a placeholder written in upper case and in lower case.
                string[] orgs =
                [
                    .. new[]
                    {
                        org,
                        ServiceOwnerPolicy.OrgPlaceholder,
                        ServiceOwnerPolicy.OrgPlaceholder.ToLowerInvariant(),
                        application?.Id.Org,
                    }.OfType<string>(),
                ];
                string[] apps =
                [
                    .. new[]
                    {
                        app,
                        ServiceOwnerPolicy.AppPlaceholder,
                        ServiceOwnerPolicy.AppPlaceholder.ToLowerInvariant(),
                        application?.Id.App,
                    }.OfType<string>(),
                ];
                foreach (var use in required)
                {
                    var others = rules
                        .Where(r => V9ServiceOwnerPolicy.CanGrantOthers(r.Rule, orgs, apps, use.Action))
                        .ToList();
                    if (others.Count == 0)
                        continue;

                    const string require =
                        "The data types a signing task keeps its signatures and signee states in require the action";
                    const string ownerOnly = "when the policy grants the action to the service owner only.";
                    var what = use switch
                    {
                        { ToWrite: false } =>
                            $"{require} to read, which keeps the stored data to the app {ownerOnly} The stored data holds national identity numbers. If users are to read it, see that the rule(s) grant the action to those users and the service owner only. If not, name an action of their own in actionRequiredToRead of those data types.",
                        { ToRead: false } =>
                            $"{require} to write, which leaves writing that data to the app {ownerOnly} Name an action of their own in actionRequiredToWrite of those data types.",
                        _ =>
                            $"{require} to read and to write, which keeps that data to the app {ownerOnly} Name an action of their own in actionRequiredToRead and actionRequiredToWrite of those data types. If users are to read the stored data, which holds national identity numbers, name a separate action in actionRequiredToRead and grant that one to those users and the service owner.",
                    };
                    _run.Report(
                        Finding.Manual(
                            "signing.grantsOthers",
                            $"In {file.Path}, rule(s) {string.Join(", ", others.Select(r => $"'{r.Rule.Id}'"))} can grant the action '{use.Action}' on {org}/{app} to others than the service owner {org}. {what}",
                            [.. others.Select(r => new Evidence(file.Path, r.Entry.Range.Start.Line, r.Rule.Id))]
                        )
                    );
                }
            }
        }

        private void ReportUnknownDataTypes()
        {
            var named = _tasks
                .SelectMany(task =>
                    new[]
                    {
                        (
                            Task: $"Signing task '{task.Id}'",
                            Setting: "signatureDataType",
                            Id: task.SignatureDataType,
                            Where: task.Where(_process)
                        ),
                        (
                            Task: $"Signing task '{task.Id}'",
                            Setting: "signeeStatesDataTypeId",
                            Id: task.SigneeStatesDataType,
                            Where: task.Where(_process)
                        ),
                    }
                )
                .Concat(
                    _others.Select(task =>
                        (
                            Task: $"Task '{task.Id}'",
                            Setting: "signatureDataType",
                            Id: task.SignatureDataType,
                            Where: task.Where(_process)
                        )
                    )
                );
            var reported = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (task, setting, id, where) in named)
            {
                if (id is null || Find(id) is not null)
                    continue;

                if (_unread.TryGetValue(id, out var problem))
                {
                    if (problem is not null && reported.Add(id))
                        _run.Report(Finding.Unreadable(_metadata.Path, problem));
                    continue;
                }

                _run.Report(
                    Finding.Manual(
                        "signing.unknownDataType",
                        $"{task} names the data type '{id}' in <altinn:{setting}>, and {_metadata.Path} has no data type with that id, so the upgrade could not set it up. Add the data type with allowedContributors of [\"{AppOwned}\"], and with actionRequiredToRead and actionRequiredToWrite of an action that the policy grants to the service owner only.",
                        [where]
                    )
                );
            }
        }
    }

    private sealed class SigningTask(ProcessTaskEntry entry, string id)
    {
        public ProcessTaskEntry Entry { get; } = entry;
        public string Id { get; } = id;

        // The data type the task keeps its signatures in, which becomes one of its own when the upgrade gives it one.
        public string? SignatureDataType { get; set; }
        public string? SigneeStatesDataType { get; init; }
        public bool RunDefaultValidator { get; init; }
        public bool HasValidatorElement { get; init; }

        // Whether a signee provider says who is to sign in the task.
        public bool HasSignees { get; init; }
        public bool ListsSign { get; init; }

        public Evidence Where(OpenFile<FormsProcessDocument> process) => new(process.Path, Entry.Range.Start.Line, Id);
    }

    // A task of another type than signing that has a signature configuration.
    private sealed record OtherTask(ProcessTaskEntry Entry, string Id, string? SignatureDataType)
    {
        public Evidence Where(OpenFile<FormsProcessDocument> process) => new(process.Path, Entry.Range.Start.Line, Id);
    }

    // A data type as the app reads it, and as the upgrade leaves it.
    private sealed class DataType(string id)
    {
        public string Id { get; } = id;

        // Where the file has it, or null for one this run adds.
        public DataTypeEntry? Entry { get; init; }
        public ValueList<string>? TaskIds { get; init; }
        public bool IsAppOwned { get; set; }
        public int MinCount { get; init; }
        public int MaxCount { get; init; }
        public string? ReadAction { get; set; }
        public string? WriteAction { get; set; }

        // Whether the upgrade sets a minCount of 1 on it.
        public bool MinCountSet { get; set; }
    }

    /// <summary>A signing task in which nothing requires a signature, and what would.</summary>
    /// <param name="Task">The task.</param>
    /// <param name="Signatures">The data type the task keeps its signatures in.</param>
    /// <param name="AddsValidator">Whether the task has signees that the signing validator would require.</param>
    /// <param name="NeedsMinCount">Whether the data type has no <c>minCount</c> above 0.</param>
    /// <param name="NeedsListing">
    /// Whether a <c>minCount</c> would apply in the task only if the data type's <c>taskIds</c> listed it.
    /// </param>
    private sealed record Unenforced(
        SigningTask Task,
        DataType Signatures,
        bool AddsValidator,
        bool NeedsMinCount,
        bool NeedsListing
    )
    {
        // What to do, from the fix of Describe, when the upgrade knows better than that alone.
        public Func<string, string>? FixInstead { get; set; }

        // Why the upgrade leaves the task as it is, or null when it makes the task require a signature.
        public string? LeftBecause { get; set; }

        // The taskIds the upgrade sets on the data type, or null when it sets none.
        public ValueList<string>? TaskIdsSet { get; set; }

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
                    : $"the minCount of {signatures} applies in a task only when the data type's taskIds lists the task or {ValidatorSetting} is true",
                char.ToUpperInvariant(steps[0]) + steps[1..]
            );
        }
    }
}
