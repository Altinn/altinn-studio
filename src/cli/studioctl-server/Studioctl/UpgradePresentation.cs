using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Studioctl;

/// <summary>
/// Project the internal report onto the existing CLI contract. Rules can change their
/// execution boundaries without exposing internal IDs or changing how clients group steps.
/// </summary>
internal static partial class UpgradePresentation
{
    public static IEnumerable<UpgradeStep> Steps(AppUpgradeResult result)
    {
        // A decision has a disposition. Descriptions attached to an existing message
        // (such as a C# API usage) already have a complete CLI representation.
        var decisions = (result.Summary?.Findings ?? [])
            .Where(f => f.Disposition.HasValue && f.RuleId is not null)
            .ToLookup(f => f.RuleId, StringComparer.Ordinal);
        var i = 0;
        while (i < result.Steps.Count)
        {
            var step = result.Steps[i++];
            // Layouts are now parsed and saved once. Keep the text-resource check between
            // the two layout checks in the public contract, including on a no-op rerun.
            if (
                step is { RuleId: "layouts.documents", Parts: [var layouts, var markers] }
                && i < result.Steps.Count
                && result.Steps[i].RuleId == "app.requiredIndicatorTexts"
            )
            {
                yield return layouts;
                yield return result.Steps[i++];
                yield return markers;
                continue;
            }
            if (step.IsUnchanged && step.RuleId is "csharp.encoding" or "csharp.names")
                continue;

            // Batch edits share a single rule but keep their original check results.
            if (step.Parts.Count > 0)
            {
                foreach (var part in step.Parts)
                    yield return part;
                continue;
            }

            if (!decisions.Contains(step.RuleId))
            {
                yield return step;
                continue;
            }

            var messages = decisions[step.RuleId]
                .Where(finding => !AlreadyReported(step, finding))
                .SelectMany(Messages);
            yield return step with
            {
                Messages = [.. messages, .. step.Messages],
            };
        }
    }

    private const string FileNameSummary =
        "These app files and folders differ only in case from the names v9 reads, and v9 matches names "
        + "case-sensitively on every operating system, as the Linux container always did. Rename them, with git mv "
        + "on a case-insensitive file system so that git records the change:";

    internal static IEnumerable<UpgradeMessage> Messages(UpgradeFinding finding)
    {
        if (finding.Code.StartsWith("v9.api.", StringComparison.Ordinal))
        {
            foreach (var message in RemovedApiMessages(finding))
                yield return message;
        }
        else if (finding.Code == "app.fileNameCase")
        {
            yield return new UpgradeMessage(FileNameSummary, UpgradeMessageStatus.Todo);
            foreach (var site in finding.Evidence)
            {
                if (site.FileName is not { } correction)
                    throw new InvalidDataException("Missing file name correction.");
                var kind = correction.IsFolder ? "folder" : "file";
                yield return new UpgradeMessage(
                    $"{AppPaths.ProjectRelative(site.Path)}: rename the {kind} to {correction.ExpectedName}",
                    UpgradeMessageStatus.Warning
                );
            }
        }
        else
            yield return new UpgradeMessage(Text(finding), Status(finding));
    }

    private static string Location(string relativePath, int line) =>
        line == 0 ? relativePath : $"{relativePath}:{line}";

    internal static string FileError(FileFailure failure) =>
        failure.AccessDenied ? $"{failure.Diagnostic} {FileAccessDiagnostics.Hint}" : failure.Diagnostic;

    private static string CustomTaskTypes(UpgradeFinding finding)
    {
        var customTypes = finding
            .Evidence.Select(e => e.Task)
            .OfType<ProcessTaskLocation>()
            .GroupBy(task => task.Type, StringComparer.Ordinal)
            .Select(group =>
            {
                var ids = group.Select(task => task.Id).OfType<string>().ToList();
                return ids.Count == 0 ? $"'{group.Key}'" : $"'{group.Key}' ({string.Join(", ", ids)})";
            });
        return $"The process uses the custom task type(s) {string.Join(", ", customTypes)}. Instances started under v8 "
            + "store their current task's type, so keep the same Type string when you port each task class to v9, "
            + "or those instances can't finish the task.";
    }

    // Package resolution keeps the original tool error on the local step. Its
    // structured explanation leaves out tool output that may include feed details.
    private static bool AlreadyReported(UpgradeStep step, UpgradeFinding finding) =>
        finding.Code is "project.packageSearchFailed" or "project.noCompatibleTarget"
        && step.Messages.Any(message => message.Status == UpgradeMessageStatus.Failed);

    private static UpgradeMessageStatus Status(UpgradeFinding finding) =>
        (finding.Severity, finding.Disposition) switch
        {
            (UpgradeSeverity.Error, _) or (_, UpgradeDisposition.Failed) => UpgradeMessageStatus.Failed,
            (UpgradeSeverity.Manual, _) or (_, UpgradeDisposition.Manual) => UpgradeMessageStatus.Todo,
            (UpgradeSeverity.Review, _) => UpgradeMessageStatus.Warning,
            (_, UpgradeDisposition.Verified or UpgradeDisposition.Checked) => UpgradeMessageStatus.Ok,
            (_, UpgradeDisposition.Blocked or UpgradeDisposition.Unchanged) => UpgradeMessageStatus.Skip,
            _ => UpgradeMessageStatus.Info,
        };

    private static string Text(UpgradeFinding finding) =>
        finding.Code switch
        {
            "process.customTaskTypes" => CustomTaskTypes(finding),
            "csharp.asciiEdits" =>
                $"Limited C# edits to ASCII in {finding.Evidence.Count} file(s) with a legacy encoding.",
            "assets.reviewIndex" => $"Review {AppPaths.Index}. The browser assets cannot be migrated automatically.",
            "pdf.reviewLayout" when finding.Evidence is [{ Pdf: { } pdf }] =>
                $"Review the custom PDF layout '{pdf.LayoutName}' for task '{pdf.TaskId}'. It cannot be moved automatically to its own service task layout.",
            "project.uneditableVersion" =>
                "Review the shared package version. Use explicit v8 versions on the app project references or update the dependencies manually.",
            "project.packageSearchFailed" => "Package search failed. Check access to the configured NuGet sources.",
            "project.noCompatibleTarget" =>
                "No compatible Altinn.App.Api and Altinn.App.Core versions were found in the configured NuGet sources.",
            _ when finding.Code.StartsWith("metadata.", StringComparison.Ordinal) => MetadataText(finding),
            _ when finding.RuleId == "layouts.tasks" => LayoutText(finding),
            _ => Fallback(finding),
        };

    private static string MetadataText(UpgradeFinding finding)
    {
        var file = AppPaths.Metadata[(AppPaths.App.Length + 1)..];
        var bindings = finding.Evidence.Select(e => e.Binding).OfType<TaskBindingLocation>();
        var ids = string.Join(", ", bindings.Select(b => $"'{b.DataTypeId ?? "<unknown>"}'").Distinct());
        if (finding.Disposition == UpgradeDisposition.Blocked)
            return $"Skipped taskId migration for data type(s) {ids} in {file}. Resolve the prerequisite and rerun the upgrade.";

        return finding.Code switch
        {
            "metadata.convertTaskId" =>
                $"Replaced taskId with taskIds on data type(s) {ids} in {file}; v9 reads only taskIds.",
            "metadata.redundantTaskId" =>
                $"Removed taskId from data type(s) {ids} in {file}: their taskIds lists the same task, and v9 reads only taskIds.",
            "metadata.emptyTaskId" =>
                $"Removed the empty taskId from data type(s) {ids} in {file}: it bound them to no task.",
            "metadata.invalidTaskId" =>
                $"Data type(s) {ids} in {file} have a taskId that is not a string, and v9 cannot read the file with it. Replace it with \"taskIds\": [\"<task id>\"], or remove it.",
            "metadata.invalidTaskIds" =>
                $"Data type(s) {WithTasks(bindings)} in {file} have a taskIds that is not a list of task ids. Make taskIds the list of their tasks, and remove taskId.",
            "metadata.conflictingBinding" =>
                $"Data type(s) {WithTasks(bindings)} in {file} have conflicting task bindings. Keep the intended tasks in taskIds and remove taskId.",
            "metadata.duplicateBinding" =>
                $"Data type(s) {ids} in {file} have repeated task bindings. Keep one taskIds property per data type and remove the old taskId declarations.",
            "metadata.repeatedId" =>
                $"More than one data type in {file} is named '{finding.Subject}'. Review the declarations and their references together.",
            "metadata.ambiguousDataType" =>
                $"Give each data type in {file} one unique ID before migrating task bindings for {ids}.",
            "metadata.duplicateDataTypes" => $"Combine the declarations in {file} into one dataTypes array.",
            "metadata.unreadable" =>
                $"Could not read {file}. Check the UTF-8 encoding, JSON syntax and dataTypes array.",
            "metadata.verificationFailed" =>
                $"The proposed edit to {file} did not preserve the intended task bindings.",
            "metadata.duplicateEFormidling" => $"Keep one eFormidling configuration in {file} and rerun the upgrade.",
            "metadata.pdfBinding" =>
                $"Check enablePdfCreation, appLogic and the task declarations in {file}. The original PDF flags and process were kept.",
            _ => Fallback(finding),
        };
    }

    private static string WithTasks(IEnumerable<TaskBindingLocation> bindings) =>
        string.Join(", ", bindings.Select(b => $"'{b.DataTypeId ?? "<unknown>"}' (taskId '{b.TaskId}')"));

    private static string LayoutText(UpgradeFinding finding)
    {
        var source = finding.Evidence.Select(e => e.Layout).OfType<LayoutSetLocation>().FirstOrDefault();
        var set = source?.LayoutSetId;
        var task = finding.Subject;
        return finding.Code switch
        {
            "task.defaultDataType.missing" =>
                $"Layout set '{set}' had no dataType in layout-sets.json. Connect the data model for task '{task}' and rerun the upgrade.",
            "task.defaultDataType.notFound" =>
                $"Declare '{source?.DataType}' in applicationmetadata.json or correct the mapping of layout set '{set}' to task '{task}'.",
            "task.defaultDataType.unavailable" =>
                $"Check applicationmetadata.json and its dataTypes array before migrating task '{task}'.",
            "task.defaultDataType.process" => $"Repair the declaration of task '{task}' in process.bpmn.",
            "task.defaultDataType.unknownTaskType" =>
                $"Check the type of task '{task}' in process.bpmn. For a custom task, verify whether it needs a default data type.",
            "task.defaultDataType.conflict" =>
                $"Check Settings.json for task '{task}' against layout set '{set}' and its mapping.",
            "task.defaultDataType.ambiguous" => LayoutConflict(finding),
            "layout.mapping.invalid" =>
                "Check layout-sets.json. Each layout set and task ID must name a single UI folder.",
            "layout.settings.conflict" =>
                "Check the spelling and contents of ui/Settings.json against uiSettings in layout-sets.json.",
            "layout.subform.task" =>
                $"Layout set '{set}' is a subform. To show the same pages for task '{task}', copy folder '{set}' to '{task}'"
                    + (source?.Type is null ? "." : " and remove \"type\" from the copy's Settings.json."),
            _ => Fallback(finding),
        };
    }

    private static string LayoutConflict(UpgradeFinding finding)
    {
        var target = finding.Subject;
        var sets = string.Join(
            ", ",
            finding.Evidence.Select(e => e.Layout).OfType<LayoutSetLocation>().Select(s => $"'{s.LayoutSetId}'")
        );
        return finding.ActionId switch
        {
            "resolveSettingsPath" =>
                $"Make sure Settings.json in '{target}' is a file and matches this spelling and case.",
            "checkLayoutFolderName" =>
                $"Check the name and case of layout folder '{target}' and move any file occupying that path.",
            "deduplicateLayoutSet" =>
                $"Give each layout set named '{target}' a unique ID, including on case-insensitive filesystems.",
            "resolveLayoutMapping" =>
                $"Layout sets {sets} map to '{target}'. Consolidate them or give them distinct task folders.",
            "avoidSourceOverwrite" =>
                $"Folder '{target}' is also a source for another layout set. Check the mappings of {sets}.",
            "resolveDestination" =>
                $"Move the file or differently spelled folder occupying '{target}' before migrating {sets}.",
            "restoreLayoutFolder" =>
                $"Restore layout set {sets} or task folder '{target}' before rerunning the upgrade.",
            "reconcileFolders" =>
                $"Compare layout set {sets} with the existing task folder '{target}' and keep the intended content.",
            _ => Fallback(finding),
        };
    }

    private static string Fallback(UpgradeFinding finding) =>
        string.Join(
            " ",
            new[] { finding.Title ?? finding.Code, finding.Subject, finding.Guidance }.Where(value =>
                !string.IsNullOrEmpty(value)
            )
        );
}
