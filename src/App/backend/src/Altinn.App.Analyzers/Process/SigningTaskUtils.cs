using System.Xml;
using System.Xml.Linq;
using Altinn.App.Analyzers.Metadata;
using Altinn.App.Analyzers.Utils;

namespace Altinn.App.Analyzers.Process;

/// <summary>
/// Checks what keeps the signatures of a signing task trustworthy, which is configuration that the app runs without.
/// <para>
/// A signing task must not let an instance leave unsigned. Leaving the task is a matter for validation, not for who
/// may sign (ProcessEngineAuthorizer), and of what the runtime validates by itself, two things require a signature:
/// <list type="bullet">
/// <item>
/// SigningTaskValidator, which runs only when <c>runDefaultValidator</c> is true. It requires the <c>minCount</c> of
/// the signature data type, and a signature from every signee of a signee provider, which can name none.
/// </item>
/// <item>
/// DefaultTaskValidator, which requires the <c>minCount</c> of a data type only in a task its <c>taskIds</c> lists.
/// </item>
/// </list>
/// Both count every signature in the data type, whichever task it was made in.
/// </para>
/// <para>
/// And only the app may write the signatures and signee states. Reading them is for the app too, unless the
/// service owner lets users read. A data type's <c>actionRequiredToRead</c> and <c>actionRequiredToWrite</c>
/// restrict each to those the policy grants the action. The app reads and writes a data type that has one as the
/// service owner (SigningInstanceDataAccessorExtensions), and tells users who has signed through its own API
/// (SigningController). Users need a read action only for the stored data, which holds national identity
/// numbers. This holds for the signatures of every task that has a signature
/// configuration: the sign action stores a signature there whatever the task's type and the actions it lists
/// (SigningUserAction). Only a signing task stores signee states.
/// </para>
/// <para>
/// And the data a task signs must stay as it was signed, so the task's own form data that it signs must not have
/// shadow fields, which are for data to remove when the task ends (CommonTaskFinalization).
/// </para>
/// </summary>
internal static class SigningTaskUtils
{
    private const string SigningTaskType = "signing";

    /// <summary>The action the runtime abandons a task on (ProcessEngine).</summary>
    private const string RejectAction = "reject";

    /// <summary>
    /// Appends a diagnostic for every signing task an instance can reach in which neither validator requires a
    /// signature of the task's own, for each data type a task an instance can reach keeps signatures or signee
    /// states in that does not require an action to read and to write, and for each data type of such a task's own
    /// form data that the task signs and that has shadow fields.
    /// </summary>
    internal static void CollectDiagnostics(
        ImmutableArray<AdditionalText> additionalFiles,
        CancellationToken token,
        List<Diagnostic> diagnostics
    )
    {
        var processFile = ProcessFile.FindSingle(additionalFiles);
        var metadataFile = MetadataFile.FindSingle(additionalFiles);
        if (
            processFile is null
            || metadataFile is null
            || ProcessFile.TryParse(processFile, token) is not { } parsed
            || MetadataFile.TryRead(metadataFile, token) is not { } metadata
            || ProcessFile.SingleProcess(parsed.Document) is not { } process
        )
        {
            return;
        }

        var graph = new ProcessGraph(process);
        var reachable = graph.ReachableIds();
        var tasks = new List<(string Id, XElement Config, bool IsSigningTask)>();
        foreach (var task in process.Elements())
        {
            if (
                (task.Name == ProcessFile.Task || task.Name == ProcessFile.ServiceTask)
                && task.Attribute("id")?.Value is { Length: > 0 } id
                && reachable.Contains(id)
                && task.Element(ProcessFile.ExtensionElements)?.Element(ProcessFile.TaskExtension) is { } extension
                && extension.Element(ProcessFile.Altinn + "signatureConfig") is { } signatureConfig
            )
            {
                tasks.Add((id, signatureConfig, extension.Element(ProcessFile.TaskType)?.Value == SigningTaskType));
            }
        }

        foreach (var (taskId, config, isSigningTask) in tasks)
        {
            if (
                isSigningTask
                && FindUnenforced(config, taskId, tasks, graph, metadata.DataTypes) is (var anchor, var reason, var fix)
            )
            {
                diagnostics.Add(
                    Diagnostic.Create(
                        Diagnostics.Process.SigningTaskRequiresNoSignature,
                        FileLocationHelper.GetXmlElementLocation(processFile, parsed.Content, anchor),
                        taskId,
                        reason,
                        fix
                    )
                );
            }

            foreach (var (setting, what, signingTaskOnly) in _keptData)
            {
                if (
                    (signingTaskOnly && !isSigningTask)
                    || config.Element(ProcessFile.Altinn + setting) is not { } element
                    || metadata.DataTypes.Find(element.Value) is not { } dataType
                    || MissingRequiredActions(dataType) is not { } lacks
                )
                {
                    continue;
                }

                diagnostics.Add(
                    Diagnostic.Create(
                        Diagnostics.Process.SigningDataTypeNotRestricted,
                        FileLocationHelper.GetXmlElementLocation(processFile, parsed.Content, element),
                        taskId,
                        what,
                        dataType.Id,
                        lacks
                    )
                );
            }

            foreach (var (entry, dataType) in FindSignedShadowFields(config, taskId, metadata.DataTypes))
            {
                diagnostics.Add(
                    Diagnostic.Create(
                        Diagnostics.Process.SignedFormDataHasShadowFields,
                        FileLocationHelper.GetXmlElementLocation(processFile, parsed.Content, entry),
                        taskId,
                        dataType.Id
                    )
                );
            }
        }
    }

    /// <summary>
    /// The data types of the task's own form data that it signs and that have shadow fields, each with the first
    /// <c>dataTypesToSign</c> entry that names it. The sign action signs every data type an entry names, ignoring case
    /// (SigningUserAction). The task's own form data is every data type with a classRef that is bound to the task,
    /// which the task end cleans (CommonTaskFinalization).
    /// </summary>
    private static IEnumerable<(XElement Entry, MetadataDataType DataType)> FindSignedShadowFields(
        XElement config,
        string taskId,
        MetadataDataTypes dataTypes
    )
    {
        var entries = config
            .Elements(ProcessFile.Altinn + "dataTypesToSign")
            .Elements(ProcessFile.Altinn + "dataType")
            .ToList();
        foreach (var dataType in dataTypes.All)
        {
            if (
                dataType.HasClassRef
                && dataType.HasShadowFields
                && dataType.TaskIds?.Exists(t => t.Value == taskId) is true
                && entries.Find(e => string.Equals(e.Value, dataType.Id, StringComparison.OrdinalIgnoreCase))
                    is { } entry
            )
            {
                yield return (entry, dataType);
            }
        }
    }

    /// <summary>
    /// The settings that name a data type a task keeps signing data in, what it keeps there, and whether only a
    /// signing task does.
    /// </summary>
    private static readonly (string Setting, string What, bool SigningTaskOnly)[] _keptData =
    [
        ("signatureDataType", "its signatures", false),
        ("signeeStatesDataTypeId", "its signee states", true),
    ];

    /// <summary>Which required action the data type lacks, or null when it has both.</summary>
    private static string? MissingRequiredActions(MetadataDataType dataType) =>
        (dataType.ActionRequiredToRead is not null, dataType.ActionRequiredToWrite is not null) switch
        {
            (true, true) => null,
            (false, true) => "no actionRequiredToRead",
            (true, false) => "no actionRequiredToWrite",
            (false, false) => "neither actionRequiredToRead nor actionRequiredToWrite",
        };

    /// <summary>
    /// Why nothing requires a signature of the task's own and how to fix it, or null when something does. A
    /// configuration the app cannot use, which other rules report, is left alone.
    /// </summary>
    private static (XElement Anchor, string Reason, string Fix)? FindUnenforced(
        XElement config,
        string taskId,
        List<(string Id, XElement Config, bool IsSigningTask)> tasks,
        ProcessGraph graph,
        MetadataDataTypes dataTypes
    )
    {
        // SigningTaskValidator reads the first data type with the id, DefaultTaskValidator every one.
        var signatureDataType = config.Element(ProcessFile.Altinn + "signatureDataType");
        if (
            signatureDataType?.Value is not { } signatureDataTypeId
            || dataTypes.Find(signatureDataTypeId) is not { MinCount: { } minCount }
        )
        {
            return null;
        }

        var runDefaultValidatorElement = config.Element(ProcessFile.Altinn + "runDefaultValidator");
        if (ReadBoolean(runDefaultValidatorElement) is not { } runDefaultValidator)
        {
            return null;
        }

        var minCountAppliesInTask = dataTypes.All.Exists(dataType =>
            dataType.Id == signatureDataTypeId
            && dataType.MinCount > 0
            && dataType.TaskIds?.Exists(t => t.Value == taskId) is true
        );
        if (minCountAppliesInTask || (runDefaultValidator && minCount > 0))
        {
            return FindSharedSignatures(signatureDataType, taskId, tasks, graph, dataTypes);
        }

        var signatures = $"the data type '{signatureDataTypeId}'";
        var setting = ProcessFile.Tag("signatureConfig") + ProcessFile.Tag("runDefaultValidator");
        var anchor = runDefaultValidatorElement ?? config;
        const string SetMinCount = "the data type's minCount to the fewest signatures the task needs, 1 or more";
        if (runDefaultValidator)
        {
            // Every signee must then sign, but only a minCount holds when the signee provider names no signees.
            var hasSigneeProvider = !string.IsNullOrEmpty(
                config.Element(ProcessFile.Altinn + "signeeProviderId")?.Value
            );
            return (
                anchor,
                hasSigneeProvider
                    ? $"{signatures} has no minCount above 0, and the signee provider can name no signees"
                    : $"{signatures} has no minCount above 0",
                $"Set {SetMinCount}"
            );
        }

        if (minCount > 0)
        {
            return (
                anchor,
                $"{setting} is not true, and the minCount of {signatures} applies only in a task that its taskIds lists",
                $"Set {setting} to true"
            );
        }

        return (
            anchor,
            $"{setting} is not true, and {signatures} has no minCount above 0",
            $"Set {setting} to true, and {SetMinCount}"
        );
    }

    /// <summary>
    /// The earlier task whose signatures count in this one because the two share a signature data type, or null. A
    /// signing task counts as earlier when an instance can move on from it to this one without rejecting it:
    /// abandoning a signing task removes the signatures in its data type (SigningService). A task of another type
    /// keeps its signatures however an instance leaves it, so it counts whenever an instance can move on from it to
    /// this one. A task the data type's <c>taskIds</c> leaves out has no signatures there: Storage stores a data
    /// element only in a task its data type allows (ApplicationService.ValidateDataTypeForApp).
    /// <para>
    /// The task's own earlier signatures are not reported when an instance can come back to it: they are signatures
    /// of this task, and SignatureHashValidator turns down one whose signed data has changed since.
    /// </para>
    /// </summary>
    private static (XElement Anchor, string Reason, string Fix)? FindSharedSignatures(
        XElement signatureDataType,
        string taskId,
        List<(string Id, XElement Config, bool IsSigningTask)> tasks,
        ProcessGraph graph,
        MetadataDataTypes dataTypes
    )
    {
        foreach (var (otherId, otherConfig, otherIsSigningTask) in tasks)
        {
            if (
                otherId == taskId
                || otherConfig.Element(ProcessFile.Altinn + "signatureDataType")?.Value != signatureDataType.Value
                || !dataTypes.All.Exists(dataType =>
                    dataType.Id == signatureDataType.Value
                    && (
                        dataType.TaskIds is not { Count: > 0 } taskIds
                        || taskIds.Exists(allowed => allowed.Value == otherId)
                    )
                )
            )
            {
                continue;
            }

            var later = otherIsSigningTask
                ? graph.ReachableWithout(otherId, RejectAction)
                : graph.ReachableFrom(otherId);
            if (later.Contains(taskId))
            {
                var other = otherIsSigningTask ? "signing task" : "task";
                return (
                    signatureDataType,
                    $"the data type '{signatureDataType.Value}' also holds the signatures of the {other} "
                        + $"'{otherId}', which count in this task",
                    "Give the task a signatureDataType of its own"
                );
            }
        }

        return null;
    }

    /// <summary>
    /// The element's value as XmlSerializer reads a <c>bool</c>: false when the element is absent, and null when the
    /// app cannot read the value, which ALTINNAPP1020 reports.
    /// </summary>
    private static bool? ReadBoolean(XElement? element)
    {
        if (element is null)
        {
            return false;
        }

        try
        {
            return XmlConvert.ToBoolean(element.Value);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
