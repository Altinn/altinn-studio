using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private static string? ProcessText(UpgradeFinding finding)
    {
        if (!finding.Code.StartsWith("process.", StringComparison.Ordinal))
            return null;
        var process = AppPaths.ProjectRelative(AppPaths.Process);
        return (finding.Code, finding.Detail) switch
        {
            ("process.unreadableModelSettings", TaskUiModelIssue issue) =>
                $"{finding.Evidence[0].Path} is not valid JSON for task settings or has ambiguous declarations, "
                    + $"so the data model of {ModelOwner(issue.Owner, finding.Subject)} was not read from it.",
            ("process.unreadableModelMapping", TaskUiModelIssue { Failure: { } error } issue) =>
                $"{finding.Evidence[0].Path} is not valid JSON ({ProcessDiagnostic(error)}), so the data model of {ModelOwner(issue.Owner, finding.Subject)} was not read from it.",
            ("process.unreadableCustomTasks", ProcessReadFailure error) =>
                $"Could not read {process} ({ProcessDiagnostic(error)}); skipped the check for custom task types. Fix the file "
                    + "and run the upgrade again.",
            ("process.unreadableServiceTasks", ProcessReadFailure error) =>
                $"Could not read {process} ({ProcessDiagnostic(error)}); skipped changing built-in service task types on "
                    + "bpmn:task elements to bpmn:serviceTask. Fix the file and run the upgrade again.",
            ("process.renameServiceTasks", _) =>
                $"Could not change task(s) {ServiceTaskNames(finding)} in {process} safely; left the file unchanged. Change "
                    + "each from bpmn:task to bpmn:serviceTask by hand: v9 does not build or start while a built-in "
                    + "service task type is on a bpmn:task element.",
            ("process.renamedServiceTasks", _) =>
                $"Changed task(s) {ServiceTaskNames(finding)} in {process} from bpmn:task to bpmn:serviceTask, the element v9 "
                    + "requires for a built-in service task type.",
            ("process.feedbackDeployWindow", _) => DeployWindowAdvice(finding.Subject),
            ("process.removeReceiptWait", FeedbackPredecessor { WaitsForReceipt: { } service } before) =>
                $"Remove the feedback task '{finding.Subject}' after the {ReceiptSender(service)} service task "
                    + $"'{before.TaskId}'. In v8 it held the instance until the receipt arrived. In v9 the "
                    + "service task waits for the receipt itself, and nothing moves an instance on from the "
                    + "feedback task, so instances would wait there for good. That includes instances already "
                    + "waiting in it when the first v9 version is deployed, so deploy that version at a quiet "
                    + "time, when none is waiting. "
                    + WaitingInstancesQuery(finding.Subject)
                    + " Keep the task only if it is a step of its own, such as a review by the service owner, "
                    + "that your system ends with process/next.",
            ("process.reviewFeedback", FeedbackPredecessor before) =>
                $"The feedback task '{finding.Subject}' follows the service task '{before.TaskId}'. In v9 "
                    + "the process stays on a service task until its work is done, and the app shows a waiting "
                    + "page meanwhile, so the feedback task may only be v8's way of waiting, and now needs a "
                    + "process/next of its own to end. Remove it if it only waits for the service task; keep "
                    + "it if it is a step of its own, such as a review by the service owner. "
                    + DeployWindowAdvice(finding.Subject),
            _ => ConfirmationText(finding) ?? ServicePageText(finding),
        };
    }

    private static string ModelOwner(TaskUiOwner owner, string id) =>
        owner == TaskUiOwner.Task ? $"task '{id}'" : $"layout set '{id}'";

    private static string ProcessTaskIds(UpgradeFinding finding) =>
        string.Join(
            ", ",
            finding.Evidence.Select(site => site.Task).OfType<ProcessTaskLocation>().Select(task => task.Id)
        );

    private static string ServiceTaskNames(UpgradeFinding finding) =>
        string.Join(", ", finding.Evidence.Select(site => $"'{site.Task?.Id ?? "<no id>"}' ({site.Task?.Type})"));

    private static string ProcessDiagnostic(ProcessReadFailure failure) =>
        failure.Error switch
        {
            ProcessReadError.NotAnObject => "The root is not an object.",
            ProcessReadError.TrailingContent => "The file has content after the root object.",
            _ => failure.Diagnostic ?? throw new InvalidDataException("Missing parser diagnostic."),
        };

    private static string ReceiptSender(ReceiptService service) =>
        service switch
        {
            ReceiptService.EFormidling => "eFormidling",
            ReceiptService.FiksArkiv => "Fiks Arkiv",
            _ => throw new ArgumentOutOfRangeException(nameof(service)),
        };

    private static string DeployWindowAdvice(string feedbackTaskId) =>
        "Deploy the first v9 version at a quiet time, when no instance is waiting in the feedback task "
        + $"'{feedbackTaskId}' for an eFormidling or Fiks Arkiv receipt: v9 won't move such an instance on when "
        + "its receipt arrives. "
        + WaitingInstancesQuery(feedbackTaskId);

    private static string WaitingInstancesQuery(string feedbackTaskId) =>
        $"To see which are waiting, search the app's instances in Storage with process.currentTask={feedbackTaskId}.";

    private static string? ConfirmationText(UpgradeFinding finding)
    {
        var file = AppPaths.ProjectRelative(AppPaths.Metadata);
        return (finding.Code, finding.Detail) switch
        {
            ("process.alreadyConfirms", null) =>
                $"{file} already sets onProcessEnd.confirm, so the app keeps confirming instances.",
            ("process.missingConfirmationMetadata", ProcessConfirmation origin) =>
                $"Could not find {file}; add \"onProcessEnd\": {{ \"confirm\": true }} to it: {ConfirmationInV8(origin)}.",
            ("process.unreadableConfirmationMetadata", ConfirmationReadFailure problem) =>
                $"Could not read {file} ({ProcessDiagnostic(problem.Failure)}); add \"onProcessEnd\": {{ \"confirm\": true }} to it "
                    + $"manually: {ConfirmationInV8(problem.Origin)}.",
            ("process.invalidEndSettings", ConfirmationSetting setting) =>
                $"{file} has an onProcessEnd that is not an object ({setting.JsonValue}). Left it as it "
                    + $"is; make it {{ \"confirm\": true }}: {ConfirmationInV8(setting.Origin)}.",
            ("process.alreadyConfirms", ProcessConfirmation origin) =>
                $"{file} already sets onProcessEnd.confirm, so the app keeps confirming instances: {ConfirmationInV8(origin)}.",
            ("process.keptConfirmation", ConfirmationSetting setting) =>
                $"{file} sets onProcessEnd.confirm to {setting.JsonValue}, so the v9 app does not "
                    + $"confirm instances as complete, while {ConfirmationInV8(setting.Origin)}. Left it as it is; set it to true if the "
                    + "service owner relies on the confirmation.",
            ("process.enabledConfirmation", ProcessConfirmation origin) =>
                $"Set onProcessEnd.confirm in {file}: {ConfirmationInV8(origin)}. The v9 tasks do not confirm, so the app confirms "
                    + "the instance as complete when the process ends instead.",
            ("process.unreadableConfirmationTasks", ProcessReadFailure error) =>
                $"Could not parse {AppPaths.ProjectRelative(AppPaths.Process)} ({ProcessDiagnostic(error)}); skipped checking whether the app "
                    + "confirmed instances in v8.",
            ("process.confirmationOverrides", ConfirmationOverrides overrides) =>
                $"MarkInstanceComplete was off in {ConfirmationOffFiles(overrides)}, so the Fiks Arkiv task did not "
                    + "confirm instances in those environments. onProcessEnd.confirm applies in every "
                    + "environment.",
            ("process.deliveryDisabled", _) =>
                $"The eFormidling task(s) {string.Join(", ", finding.Evidence.Select(site => $"'{site.Task?.Id}'"))} are disabled in every environment, so in v8 they sent nothing and "
                    + "confirmed nothing, and onProcessEnd.confirm was not set. When you enable one, also set "
                    + $"\"onProcessEnd\": {{ \"confirm\": true }} in {file} to confirm instances as complete, "
                    + "as v8 did once a shipment was delivered.",
            _ => null,
        };
    }

    private static string ConfirmationOffFiles(ConfirmationOverrides settings) =>
        string.Join(
            ", ",
            settings.BaseUsesDefault
                ? settings.OffFiles.Prepend($"{AppPaths.AppSettingsFileName} (not set, off by default)")
                : settings.OffFiles
        );

    private static string ConfirmationInV8(ProcessConfirmation origin)
    {
        var shipments = origin.EFormidlingTasks.Select(id =>
            $"the eFormidling task '{id}' confirmed the instance as complete once the shipment was delivered"
        );
        var archives = origin.FiksArkivTasks.Select(id =>
            $"the Fiks Arkiv task '{id}' confirmed the instance as complete once the archive confirmed "
            + $"the record, with MarkInstanceComplete on in {string.Join(", ", origin.SettingsFiles)}"
        );
        return $"in v8 {string.Join("; and ", shipments.Concat(archives))}";
    }

    private const string ShownWhileRunning =
        "In v9 a service task shows the pages in its pages.order, read-only, from the moment the process reaches it "
        + "until the next task shows.";

    private static string? ServicePageText(UpgradeFinding finding)
    {
        var taskId = finding.Subject;
        var displaySettings = $"{AppPaths.ProjectRelative(AppPaths.Ui)}/{taskId}/{AppPaths.TaskSettingsFileName}";
        return (finding.Code, finding.Detail) switch
        {
            ("process.unreadableServicePages", ProcessReadFailure error) =>
                $"Could not read {AppPaths.ProjectRelative(AppPaths.Process)} ({ProcessDiagnostic(error)}); skipped the pages of service tasks. Fix the file and "
                    + "run the upgrade again.",
            ("process.pendingServiceLayouts", _) =>
                $"Left the pages of service task(s) [{ProcessTaskIds(finding)}] unchanged, "
                    + "because layout-sets.json is still there. Resolve what kept it, then run the upgrade again.",
            ("process.unreadableServiceSettings", ServiceSettingsFailure problem) =>
                $"Could not read {displaySettings} of service task '{taskId}' ({(problem.Failure.Error == ProcessReadError.NotAnObject ? "it is not a JSON object" : ProcessDiagnostic(problem.Failure))}). {ShownWhileRunning} "
                    + "Keep the pages it lists only if they are meant for users waiting on the task"
                    + (problem.IsPdf ? ", and keep pdfLayoutName." : "."),
            (
                "process.removedEmptyPage"
                    or "process.removedGeneratedPage",
                ServiceTaskPages { Pages: [var page] } pages
            ) =>
                $"Removed {(finding.Code == "process.removedEmptyPage" ? $"the empty page '{page}'" : $"the page '{page}' Altinn Studio generated")} in ui/{taskId}, from pages.order and layouts/{page}.json. In v9 a "
                    + "service task shows the pages in its pages.order while it runs, so "
                    + $"{TaskName(taskId, pages)} would have shown it every time it runs. The app shows its "
                    + "own waiting view instead"
                    + (pages.IsPdf ? ", and the PDF is unchanged." : "."),
            ("process.unlistedFailurePages", ServiceTaskPages pages) =>
                $"Took the page(s) [{string.Join(", ", pages.Pages)}] out of pages.order in ui/{taskId} and "
                    + $"kept their layout files. In v8 {TaskName(taskId, pages)} showed them only when it "
                    + "failed, but v9 shows the pages in pages.order while the task runs, and its own view when "
                    + "it fails. List a page again only if it is meant for users waiting on the task"
                    + (pages.IsPdf ? ". The PDF is unchanged." : "."),
            ("process.reviewPdfPages", ServiceTaskPages pages) =>
                $"PDF task '{taskId}' lists the page(s) [{string.Join(", ", pages.Pages)}] in {displaySettings}. "
                    + $"{ShownWhileRunning} They are not part of the PDF. Remove them from pages.order (keep "
                    + "pdfLayoutName) unless they are meant for users waiting for the PDF.",
            ("process.reviewServicePages", ServiceTaskPages pages) =>
                $"{TaskName(taskId, pages)} lists the page(s) [{string.Join(", ", pages.Pages)}] in "
                    + $"{displaySettings}. {ShownWhileRunning} Keep them only if they are meant for users waiting "
                    + "on the task; otherwise empty pages.order.",
            ("process.removedServiceFolder", ServiceTaskPages pages) =>
                $"Removed ui/{taskId}, which held only its settings and listed no page, so the app read nothing from "
                    + $"it. {TaskName(taskId, pages)} shows the app's own waiting view while it runs.",
            _ => null,
        };
    }

    private static string TaskName(string taskId, ServiceTaskPages pages)
    {
        if (pages.IsPdf)
            return $"PDF task '{taskId}'";
        return pages.TaskType is null ? $"Service task '{taskId}'" : $"Service task '{taskId}' ({pages.TaskType})";
    }
}
