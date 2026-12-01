using System.Xml;
using System.Xml.Linq;
using Altinn.App.Analyzers.Metadata;
using Altinn.App.Analyzers.Utils;

namespace Altinn.App.Analyzers.Process;

/// <summary>
/// Reports a signing task that an instance can leave unsigned. Authorization does not keep it there: process next
/// without an action is allowed by the <c>write</c> right as well as <c>sign</c> (ProcessEngineAuthorizer), which is
/// how the user who sends the instance on does so once the signees have signed, and an <c>IUserActionAuthorizer</c>
/// for the sign action does not run for <c>write</c>. Only validation does, and of what the runtime validates by
/// itself, two things require a signature:
/// <list type="bullet">
/// <item>
/// SigningTaskValidator, which runs only when <c>runDefaultValidator</c> is true. It requires the <c>minCount</c> of
/// the signature data type, and a signature from every signee of a signee provider.
/// </item>
/// <item>
/// DefaultTaskValidator, which requires the <c>minCount</c> of a data type only in a task its <c>taskIds</c> lists.
/// </item>
/// </list>
/// </summary>
internal static class SigningTaskUtils
{
    private const string SigningTaskType = "signing";

    /// <summary>
    /// Appends a diagnostic for every signing task an instance can reach in which neither validator requires a
    /// signature.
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

        var reachable = new ProcessGraph(process).ReachableIds();
        foreach (var task in process.Elements())
        {
            if (
                (task.Name != ProcessFile.Task && task.Name != ProcessFile.ServiceTask)
                || task.Attribute("id")?.Value is not { Length: > 0 } taskId
                || !reachable.Contains(taskId)
                || task.Element(ProcessFile.ExtensionElements)?.Element(ProcessFile.TaskExtension) is not { } extension
                || extension.Element(ProcessFile.TaskType)?.Value != SigningTaskType
                || extension.Element(ProcessFile.Altinn + "signatureConfig") is not { } config
            )
            {
                continue;
            }

            if (FindUnenforced(config, taskId, metadata.DataTypes) is not (var anchor, var reason, var fix))
            {
                continue;
            }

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
    }

    /// <summary>
    /// Why nothing requires a signature in the task and how to fix it, or null when something does. A configuration
    /// the app cannot use, which other rules report, is left alone.
    /// </summary>
    private static (XElement Anchor, string Reason, string Fix)? FindUnenforced(
        XElement config,
        string taskId,
        MetadataDataTypes dataTypes
    )
    {
        // SigningTaskValidator reads the first data type with the id, DefaultTaskValidator every one.
        if (
            config.Element(ProcessFile.Altinn + "signatureDataType")?.Value is not { } signatureDataTypeId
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

        // SigningProcessTask resolves signees only when both are set, and checks them for null only.
        var hasSignees =
            config.Element(ProcessFile.Altinn + "signeeProviderId") is not null
            && config.Element(ProcessFile.Altinn + "signeeStatesDataTypeId") is not null;
        var minCountAppliesInTask = dataTypes.All.Exists(dataType =>
            dataType.Id == signatureDataTypeId
            && dataType.MinCount > 0
            && dataType.TaskIds?.Exists(t => t.Value == taskId) is true
        );
        if (minCountAppliesInTask || (runDefaultValidator && (minCount > 0 || hasSignees)))
        {
            return null;
        }

        var signatures = $"the data type '{signatureDataTypeId}'";
        var setting = ProcessFile.Tag("signatureConfig") + ProcessFile.Tag("runDefaultValidator");
        var anchor = runDefaultValidatorElement ?? config;
        if (runDefaultValidator)
        {
            return (
                anchor,
                $"{signatures} has no minCount above 0, and the task has no signee provider whose signees must sign",
                "Set the data type's minCount to the number of signatures the task needs"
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
            hasSignees
                ? $"Set {setting} to true, which requires every signee to sign"
                : $"Set {setting} to true, and the data type's minCount to the number of signatures the task needs"
        );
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
