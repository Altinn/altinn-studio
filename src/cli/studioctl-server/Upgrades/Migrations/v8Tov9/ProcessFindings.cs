using System.Text;
using System.Text.Json;
using System.Xml;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal static class ProcessEvidence
{
    internal static UpgradeEvidence Task(string? id, string type, int line = 0) =>
        new(AppPaths.Process, line, "") { Task = new ProcessTaskLocation(id, type) };

    internal static UpgradeEvidence TaskSettings(string folder, string symbol) =>
        new(
            TaskUiSettings.IsPlainFolderName(folder) && !folder.Contains(':')
                ? AppPaths.TaskSettings(folder)
                : AppPaths.Ui,
            0,
            symbol
        );

    internal static UpgradeEvidence Element(string id) => new(AppPaths.Process, 0, id);

    internal static UpgradeEvidence Document => new(AppPaths.Process, 0, "");
}

internal enum ProcessReadError
{
    InvalidEncoding,
    InvalidJson,
    InvalidXml,
    UnexpectedValue,
    NotAnObject,
    TrailingContent,
}

// Parser diagnostics are for the local client. A client can act on the error kind alone.
internal sealed record ProcessReadFailure(ProcessReadError Error, string? Diagnostic = null) : UpgradeDetail
{
    internal static ProcessReadFailure From(Exception error) =>
        new(
            error switch
            {
                DecoderFallbackException => ProcessReadError.InvalidEncoding,
                JsonException => ProcessReadError.InvalidJson,
                XmlException => ProcessReadError.InvalidXml,
                InvalidOperationException => ProcessReadError.UnexpectedValue,
                _ => throw new ArgumentOutOfRangeException(nameof(error)),
            },
            error.Message
        );
}

internal enum ReceiptService
{
    EFormidling,
    FiksArkiv,
}

internal sealed record FeedbackPredecessor(string TaskId, ReceiptService? WaitsForReceipt) : UpgradeDetail;

internal sealed record ProcessConfirmation(
    ValueList<string> EFormidlingTasks,
    ValueList<string> FiksArkivTasks,
    ValueList<string> SettingsFiles
) : UpgradeDetail
{
    internal UpgradeEvidence[] Evidence() =>
        [
            new(AppPaths.Metadata, 0, "onProcessEnd.confirm"),
            .. EFormidlingTasks.Select(id => ProcessEvidence.Task(id, "eFormidling")),
            .. FiksArkivTasks.Select(id => ProcessEvidence.Task(id, "fiksArkiv")),
            .. SettingsFiles.Select(file => UpgradeEvidence.InApp(file, 0, "SuccessHandling:MarkInstanceComplete")),
        ];
}

internal sealed record ConfirmationSetting(ProcessConfirmation Origin, string JsonValue) : UpgradeDetail;

internal sealed record ConfirmationReadFailure(ProcessConfirmation Origin, ProcessReadFailure Failure) : UpgradeDetail;

internal sealed record ConfirmationOverrides(bool BaseUsesDefault, ValueList<string> OffFiles) : UpgradeDetail;

internal sealed record ServiceTaskPages(string? TaskType, ValueList<string> Pages) : UpgradeDetail
{
    internal bool IsPdf => TaskType == ServiceTaskPageMigration.PdfTaskType;
}

internal sealed record ServiceSettingsFailure(bool IsPdf, ProcessReadFailure Failure) : UpgradeDetail;

internal sealed record OutgoingFlows(int Count) : UpgradeDetail;

internal sealed record GatewayDataType(string SourceTaskId, string? DataTypeId) : UpgradeDetail;

internal sealed record MissingDiagramShape(string ServiceTaskId, bool SourceIsGateway) : UpgradeDetail;

internal enum TaskUiOwner
{
    Task,
    LayoutSet,
}

internal sealed record TaskUiModelIssue(TaskUiOwner Owner, ProcessReadFailure? Failure = null) : UpgradeDetail;
