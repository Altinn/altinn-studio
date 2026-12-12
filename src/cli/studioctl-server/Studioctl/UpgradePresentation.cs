using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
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
                yield return RenderPart(layouts, result.Paths);
                yield return Render(result.Steps[i++], result.Paths);
                yield return RenderPart(markers, result.Paths);
                continue;
            }
            if (step.IsUnchanged && step.RuleId is "csharp.encoding" or "csharp.names")
                continue;

            // Batch edits share a single rule but keep their original check results.
            if (step.Parts.Count > 0)
            {
                foreach (var part in step.Parts)
                    yield return RenderPart(part, result.Paths);
                continue;
            }

            yield return Render(step, result.Paths);
        }
    }

    private static UpgradeStep Render(UpgradeStep step, CheckoutPaths? paths)
    {
        var decisions = step.Findings.Where(f => f.Disposition.HasValue).ToArray();
        if (decisions.Length == 0)
            return step;

        return step with
        {
            Messages = [.. RenderFindings(decisions, paths), .. step.Messages],
        };
    }

    internal static UpgradeStep RenderPart(UpgradeStep part, CheckoutPaths? paths = null)
    {
        if (!part.Structured)
            return part;
        var (name, unchanged) = part.RuleId switch
        {
            "layouts.pages" => ("Layout files", "No v9 layout changes found"),
            "layouts.markers" => (
                "Required and optional field markers",
                "No redundant labelSettings.optionalIndicator settings found"
            ),
            "settings.paths" => ("Removed AppSettings keys", "No removed AppSettings keys in the appsettings files"),
            "settings.hostName" => (
                "GeneralSettings host name",
                "No GeneralSettings:HostName in the appsettings files"
            ),
            "settings.dataResponse" => (
                "JsonObjectInDataResponse feature flag",
                "No JsonObjectInDataResponse feature flag in the appsettings files"
            ),
            "settings.enforceTaskId" => (
                "EnforceDataTypeTaskId setting",
                "No AppSettings:EnforceDataTypeTaskId in the appsettings files"
            ),
            "settings.unreadable" => ("Unchecked settings", ""),
            _ => throw new InvalidDataException($"Unknown grouped step {part.RuleId}."),
        };
        return part with
        {
            Name = name,
            Messages = part.IsUnchanged
                ? [new UpgradeMessage(unchanged, UpgradeMessageStatus.Skip)]
                : [.. RenderFindings(part.Findings, paths)],
        };
    }

    internal static IEnumerable<UpgradeMessage> RenderFindings(
        IReadOnlyList<UpgradeFinding> findings,
        CheckoutPaths? paths = null
    )
    {
        if (findings.Count > 0 && findings[0].Code.StartsWith("v9.settings.", StringComparison.Ordinal))
            return SettingsMessages(findings);
        var messages = HasPendingLayoutRules(findings)
            ? PendingLayoutMessages(findings, paths?.Source)
            : findings.SelectMany(finding => Messages(finding, paths?.Source));
        return messages.Select(message => paths is null ? message : message with { Text = paths.Local(message.Text) });
    }

    private const string FileNameSummary =
        "These app files and folders differ only in case from the names v9 reads, and v9 matches names "
        + "case-sensitively on every operating system, as the Linux container always did. Rename them, with git mv "
        + "on a case-insensitive file system so that git records the change:";

    private static string CheckoutFile(string? root, string relativePath) =>
        Path.Join(root, relativePath.Replace('/', Path.DirectorySeparatorChar));

    private static string CheckoutFile(string? root, string directory, string relativePath) =>
        CheckoutFile(root, Path.Join(directory, relativePath));

    internal static IEnumerable<UpgradeMessage> Messages(UpgradeFinding finding) => Messages(finding, null);

    private static IEnumerable<UpgradeMessage> Messages(UpgradeFinding finding, string? checkoutRoot)
    {
        if (finding.Code.StartsWith("v9.api.", StringComparison.Ordinal))
        {
            foreach (var message in RemovedApiMessages(finding))
                yield return message;
        }
        else if (
            finding.Code.StartsWith("csharp.rewrite.", StringComparison.Ordinal)
            || finding.Code == "v9.csharp.encoding"
        )
        {
            foreach (var message in CSharpRewriteMessages(finding, checkoutRoot))
                yield return message;
        }
        else if (finding.Detail is RemovedUsings removed)
        {
            foreach (var file in removed.Files)
                yield return new UpgradeMessage(
                    $"Removed {file.Count} redundant using directive(s) in {CheckoutFile(checkoutRoot, AppPaths.App, file.Path)}",
                    Status(finding)
                );
        }
        else if (
            finding.Code.StartsWith("launch.", StringComparison.Ordinal)
            || finding.Code.StartsWith("validation.", StringComparison.Ordinal)
            || finding.Code.StartsWith("hiddenData.", StringComparison.Ordinal)
            || finding.Code.StartsWith("schema.", StringComparison.Ordinal)
        )
        {
            foreach (var message in AppDocumentMessages(finding, checkoutRoot))
                yield return message;
        }
        else if (finding.Code.StartsWith("texts.", StringComparison.Ordinal))
        {
            yield return new UpgradeMessage(TextResourceText(finding, checkoutRoot), Status(finding));
        }
        else if (finding.Code.StartsWith("policy.", StringComparison.Ordinal))
        {
            foreach (var message in PolicyMessages(finding))
                yield return message;
        }
        else if (finding.Code.StartsWith("maskinporten.", StringComparison.Ordinal))
        {
            foreach (var message in MaskinportenMessages(finding))
                yield return message;
        }
        else if (finding.Code.StartsWith("layouts.", StringComparison.Ordinal) || finding.Code == "v9.rules.unreadable")
        {
            foreach (var message in LayoutMessages(finding, checkoutRoot))
                yield return message;
        }
        else if (finding.Code.StartsWith("project.", StringComparison.Ordinal))
        {
            foreach (var message in ProjectMessages(finding))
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
            _ when finding.Code.StartsWith("analysis.", StringComparison.Ordinal) => AnalysisText(finding),
            _ when finding.Code.StartsWith("fiksArkiv.", StringComparison.Ordinal) => FiksArkivText(finding),
            "git.noRepository" => "Not a git repository - leaving changes unstaged",
            "git.staged" =>
                $"Staged the {finding.RequireDetail<StagedChanges>().Count} updated file(s) - run 'git status' for overview and 'git diff --cached' to review them",
            "process.customTaskTypes" => CustomTaskTypes(finding),
            "csharp.noGlobalUsings" => "The project file declares no global usings",
            "csharp.noRedundantUsings" => "No using directive duplicates the project's global usings",
            "csharp.asciiEdits" =>
                $"Limited C# edits to ASCII in {finding.Evidence.Count} file(s) with a legacy encoding.",
            _ when finding.Code.StartsWith("assets.", StringComparison.Ordinal)
                    || finding.Code == "v9.assets.conflict" => AssetsText(finding),
            "pdf.reviewLayout" when finding.Evidence is [{ Pdf: { } pdf }] =>
                $"Review the custom PDF layout '{pdf.LayoutName}' for task '{pdf.TaskId}'. It cannot be moved automatically to its own service task layout.",
            _ when finding.Code.StartsWith("metadata.", StringComparison.Ordinal) => MetadataFileText(finding)
                ?? MetadataText(finding),
            _ when finding.RuleId == "layouts.tasks" => LayoutText(finding),
            _ => ProcessText(finding) ?? PdfText(finding) ?? EFormidlingText(finding) ?? Fallback(finding),
        };

    private static string MetadataText(UpgradeFinding finding)
    {
        var file = AppPaths.ProjectRelative(AppPaths.Metadata);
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
