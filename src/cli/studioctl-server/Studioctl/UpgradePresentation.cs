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
    public static IEnumerable<RenderedUpgradeStep> Steps(AppUpgradeResult result)
    {
        if (result.Summary is not { Assessment.Steps: { Count: > 0 } steps } summary)
            yield break;
        foreach (var step in Steps(steps, result.Paths))
            yield return step;
        if (summary.StagingStep is { Findings: [{ IsFailure: false }] } staging)
            yield return Render(staging, result.Paths);
    }

    internal static IEnumerable<RenderedUpgradeStep> Steps(
        IReadOnlyList<UpgradeStep> steps,
        CheckoutPaths? paths = null
    )
    {
        var i = 0;
        while (i < steps.Count)
        {
            var step = steps[i++];
            // Layouts are now parsed and saved once. Keep the text-resource check between
            // the two layout checks in the public contract, including on a no-op rerun.
            if (
                step is { RuleId: "layouts.documents", Parts: [var layouts, var markers] }
                && i < steps.Count
                && steps[i].RuleId == "app.requiredIndicatorTexts"
            )
            {
                yield return RenderPart(layouts, paths);
                yield return Render(steps[i++], paths);
                yield return RenderPart(markers, paths);
                continue;
            }
            if (step.Findings.Count == 0 && step.RuleId is "csharp.encoding" or "csharp.names")
                continue;

            // Batch edits share a single rule but keep their original check results.
            if (step.Parts.Count > 0)
            {
                foreach (var part in step.Parts)
                    yield return RenderPart(part, paths);
                continue;
            }

            yield return Render(step, paths);
        }
    }

    internal static RenderedUpgradeStep Render(UpgradeStep step, CheckoutPaths? paths = null) =>
        RenderDecision(step.RuleId, step.Findings, step.EditCount, paths);

    internal static RenderedUpgradeStep RenderPart(UpgradePart part, CheckoutPaths? paths = null) =>
        RenderDecision(part.Id, part.Findings, 0, paths);

    private static RenderedUpgradeStep RenderDecision(
        string id,
        IReadOnlyList<UpgradeFinding> findings,
        int edits,
        CheckoutPaths? paths
    )
    {
        var label = Labels(id);
        if (findings.Count > 0)
            return new(id, label.Name, [.. RenderFindings(findings, paths)]);

        var message =
            edits > 0 && label.CleanStatus != UpgradeMessageStatus.Ok
                ? new UpgradeMessage($"Updated {edits} file(s)", UpgradeMessageStatus.Ok)
                : new UpgradeMessage(label.CleanMessage, label.CleanStatus);
        return new(id, label.Name, [message]);
    }

    internal static IEnumerable<UpgradeMessage> RenderFindings(
        IReadOnlyList<UpgradeFinding> findings,
        CheckoutPaths? paths = null
    )
    {
        var messages = GroupedMessages(findings, paths?.Source);
        return paths is null ? messages : messages.Select(message => message with { Text = paths.Local(message.Text) });
    }

    private static IEnumerable<UpgradeMessage> GroupedMessages(IReadOnlyList<UpgradeFinding> findings, string? root)
    {
        // Settings groups keep one ordering across outcomes for different files. A standalone
        // failure or a different kind of decision must never be consumed by a group renderer.
        if (
            findings.Count > 1
            && (findings.All(f => f.Detail is SettingChanges) || findings.All(f => f.Detail is ObsoletePathSettings))
        )
            return SettingsMessages(findings);

        return HasPendingLayoutRules(findings)
            ? PendingLayoutMessages(findings, root)
            : findings.SelectMany(finding => Messages(finding, root));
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
        var code = finding.Code;
        var separator = code.IndexOf('.');
        var family = separator < 0 ? code.AsSpan() : code.AsSpan(0, separator);
        return family switch
        {
            "v9" when code.StartsWith("v9.api.", StringComparison.Ordinal) => RemovedApiMessages(finding),
            "v9" when code.StartsWith("v9.settings.", StringComparison.Ordinal) => SettingsMessages([finding]),
            "v9" when code == "v9.csharp.encoding" => CSharpRewriteMessages(finding, checkoutRoot),
            "v9" when code == "v9.rules.unreadable" => LayoutMessages(finding, checkoutRoot),
            "v9" when finding.Detail is RemovedUsings removed => removed.Files.Select(file => new UpgradeMessage(
                $"Removed {file.Count} redundant using directive(s) in {CheckoutFile(checkoutRoot, AppPaths.App, file.Path)}",
                Status(finding)
            )),
            "csharp" when code.StartsWith("csharp.rewrite.", StringComparison.Ordinal) => CSharpRewriteMessages(
                finding,
                checkoutRoot
            ),
            "launch" or "validation" or "hiddenData" or "schema" => AppDocumentMessages(finding, checkoutRoot),
            "texts" => [new UpgradeMessage(TextResourceText(finding, checkoutRoot), Status(finding))],
            "policy" => PolicyMessages(finding),
            "maskinporten" => MaskinportenMessages(finding),
            "layouts" when code != "layouts.keptOnFailure" => LayoutMessages(finding, checkoutRoot),
            "project" => ProjectMessages(finding),
            "app" when code == "app.fileNameCase" => FileNameMessages(finding),
            _ => [new UpgradeMessage(Text(finding), Status(finding))],
        };
    }

    private static IEnumerable<UpgradeMessage> FileNameMessages(UpgradeFinding finding)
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

    private static string Location(string relativePath, int line) =>
        line == 0 ? relativePath : $"{relativePath}:{line}";

    private const string FileAccessHint =
        "Make sure you have write access to the app folder, and that no other program (for example Visual Studio, "
        + "VS Code or a running app) has the files open. Close it, then run the upgrade again.";

    internal static string FileError(FileFailure failure) =>
        failure.AccessDenied ? $"{failure.Diagnostic} {FileAccessHint}" : failure.Diagnostic;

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
            "migration.failed" => FileError(finding.RequireDetail<FileFailure>()),
            "layouts.keptOnFailure" =>
                "Kept all legacy rule files and layout-set folders because a migration failed. Resolve the reported error before rerunning.",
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
        string.IsNullOrEmpty(finding.Subject) ? finding.Code : $"{finding.Code} {finding.Subject}";
}
