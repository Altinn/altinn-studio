using System.Globalization;
using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Rewrites each <c>subformPdf</c> service task to the v9 configuration. In v8 the task names a Subform component
/// (<c>subformComponentId</c>) and a data type (<c>subformDataTypeId</c>), and its own UI folder holds a copy of that
/// component whose <c>layoutSet</c> names the subform's UI folder. In v9 the task names that folder directly in
/// <c>subformUiFolder</c>, takes the data type from the folder's <c>defaultDataType</c>, and needs no copy in its own
/// folder.
/// </summary>
internal sealed class SubformPdfConfig : IMigration
{
    private const string SubformPdfTaskType = "subformPdf";
    private const string SubformType = "subform";
    private const string ComponentIdName = "subformComponentId";
    private const string DataTypeIdName = "subformDataTypeId";
    private const string UiFolderName = "subformUiFolder";

    public string Id => "app.subformPdfConfig";
    public string Name => "Subform PDF tasks";
    public string CleanMessage => "No subform PDF tasks to migrate";

    public void Define(MigrationBuilder migration)
    {
        var process = migration.Edits(FormsAppFiles.Process);
        var layouts = migration.Edits(FormsAppFiles.Layouts);
        var settings = migration.Edits(FormsAppFiles.UiFolderSettings);
        var layoutSets = migration.Reads(FormsAppFiles.LayoutSets);
        var uiFiles = migration.Reads(FormsAppFiles.UiFolderFiles);
        migration.Runs(run =>
        {
            if (run.Open(process) is not { } processFile)
                return;

            var tasks = CollectTasks(processFile.Document);
            if (tasks.Count == 0)
                return;

            if (run.Read(layoutSets) is { } setsFile)
            {
                run.Report(
                    Finding.Manual(
                        "pdf.pendingSubformLayouts",
                        $"Left the subform PDF task(s) [{string.Join(", ", tasks.Select(t => t.Task.Id))}] unchanged, "
                            + "because layout-sets.json is still there. Resolve what kept it, then run the upgrade again.",
                        [new Evidence(setsFile.Path, 0, "sets"), .. tasks.Select(t => Site(processFile.Path, t))]
                    )
                );
                return;
            }

            var layoutFiles = run.Open(layouts);
            var settingsFiles = run.Open(settings);
            var rawUiFiles = run.Read(uiFiles);

            var uiFolders = rawUiFiles
                .Select(file => UiFolderOf(file.Path))
                .Concat(settingsFiles.Select(file => UiFolderOf(file.Path)))
                .Concat(layoutFiles.Select(file => UiFolderOf(file.Path)))
                .OfType<string>()
                .ToHashSet(StringComparer.Ordinal);
            var layoutsByFolder = new Dictionary<string, List<OpenFile<FormsLayoutDocument>>>(StringComparer.Ordinal);
            foreach (var file in layoutFiles)
            {
                if (TaskLayoutFolderOf(file.Path) is not { } folder)
                    continue;
                if (!layoutsByFolder.TryGetValue(folder, out var list))
                {
                    list = [];
                    layoutsByFolder.Add(folder, list);
                }
                list.Add(file);
            }
            var settingsByFolder = settingsFiles.ToDictionary(
                file => UiFolderOf(file.Path) ?? string.Empty,
                StringComparer.Ordinal
            );

            var folderStates = new Dictionary<string, FolderState>(StringComparer.Ordinal);
            var writeV8 = new V8ProcessWriter(processFile.Edit);
            var writeV9 = new V9ProcessWriter(processFile.Edit);
            var applied = new List<SubformTask>();

            foreach (var task in tasks)
            {
                run.Token.ThrowIfCancellationRequested();
                if (
                    TryApplyTask(
                        run,
                        processFile.Path,
                        task,
                        uiFolders,
                        layoutsByFolder,
                        settingsByFolder,
                        folderStates,
                        writeV8,
                        writeV9
                    )
                )
                    applied.Add(task);
            }

            if (applied.Count > 0)
            {
                run.Report(
                    Finding.Warning(
                        "pdf.subformMetadataKey",
                        $"The PDFs that subform PDF task(s) [{string.Join(", ", applied.Select(t => t.Task.Id))}] create "
                            + $"carry the metadata key {UiFolderName}, with the subform's UI folder, instead of "
                            + $"{ComponentIdName}. Update any system that receives these PDFs and reads {ComponentIdName}.",
                        [.. applied.Select(t => Site(processFile.Path, t))]
                    )
                );
            }
        });
    }

    private sealed record SubformTask(
        ProcessTaskEntry Entry,
        V8ProcessTask Task,
        V8SubformPdfConfig? V8Config,
        AppFileProblem? V8Problem,
        V9SubformPdfConfig? V9Config,
        AppFileProblem? V9Problem
    );

    private sealed record SubformCopy(
        OpenFile<FormsLayoutDocument> Page,
        LayoutComponentEntry Component,
        V8Subform Subform
    );

    private sealed class FolderState(OpenFile<FormsUiSettingsDocument> file, V9UiSettings parsed)
    {
        public OpenFile<FormsUiSettingsDocument> File { get; } = file;
        public V9UiSettings Parsed { get; } = parsed;
        public bool MarkedSubform { get; set; }
        public string? AssignedDataType { get; set; }
    }

    private static List<SubformTask> CollectTasks(FormsProcessDocument document)
    {
        var v8 = new V8ProcessParser(document);
        var v9 = new V9ProcessParser(document);
        var tasks = new List<SubformTask>();
        foreach (var entry in document.Tasks)
        {
            if (!v8.TryParse(entry, out var task, out _) || task.TaskType != SubformPdfTaskType)
                continue;

            var v8Ok = v8.TryParseSubformPdfConfig(entry, out var v8Config, out var v8Problem);
            var v9Ok = v9.TryParseSubformPdfConfig(entry, out var v9Config, out var v9Problem);
            if (v8Ok && v8Config is null)
                continue;

            tasks.Add(
                new SubformTask(entry, task, v8Config, v8Ok ? null : v8Problem, v9Config, v9Ok ? null : v9Problem)
            );
        }
        return tasks;
    }

    private static bool TryApplyTask(
        MigrationRun run,
        AppPath processPath,
        SubformTask item,
        HashSet<string> uiFolders,
        Dictionary<string, List<OpenFile<FormsLayoutDocument>>> layoutsByFolder,
        Dictionary<string, OpenFile<FormsUiSettingsDocument>> settingsByFolder,
        Dictionary<string, FolderState> folderStates,
        V8ProcessWriter writeV8,
        V9ProcessWriter writeV9
    )
    {
        var taskId = item.Task.Id;
        var site = Site(processPath, item);
        if (
            item.V8Config is null
            || item.V8Problem is not null
            || item.V9Config is not null
            || item.V9Problem is not null
        )
        {
            run.Report(
                Finding.Manual(
                    "pdf.invalidSubformConfig",
                    $"Left subform PDF task '{taskId}' unchanged, because its subformPdfConfig does not have exactly "
                        + $"one {ComponentIdName}, at most one {DataTypeIdName} and no {UiFolderName}. "
                        + SubformManualFix(taskId),
                    [site]
                )
            );
            return false;
        }

        var componentId = item.V8Config.ComponentId;
        var unreadablePages = new List<AppPath>();
        var copies = new List<SubformCopy>();
        foreach (var page in layoutsByFolder.GetValueOrDefault(taskId) ?? [])
        {
            var layoutParser = new V8LayoutParser(page.Document);
            var pageUnreadable = false;
            foreach (var entry in page.Document.Components)
            {
                if (!layoutParser.TryParse(entry, out var component, out _))
                {
                    pageUnreadable = true;
                    continue;
                }

                if (component is V8Subform subform && subform.Id == componentId)
                    copies.Add(new SubformCopy(page, entry, subform));
            }

            if (pageUnreadable)
                unreadablePages.Add(page.Path);
        }

        if (unreadablePages.Count > 0)
        {
            run.Report(
                Finding.Manual(
                    "pdf.unreadableSubformPages",
                    $"Left subform PDF task '{taskId}' unchanged because its component could not be verified. Check "
                        + $"{string.Join(", ", unreadablePages)} and run the upgrade again.",
                    [site, .. unreadablePages.Select(path => new Evidence(path))]
                )
            );
            return false;
        }

        if (copies.Count != 1)
        {
            run.Report(
                Finding.Manual(
                    "pdf.unresolvedSubformComponent",
                    $"Left subform PDF task '{taskId}' unchanged, because ui/{taskId}/layouts has "
                        + (copies.Count == 0 ? "no" : copies.Count.ToString(CultureInfo.InvariantCulture))
                        + $" Subform component with id '{componentId}', so the subform's UI folder is unknown. "
                        + SubformManualFix(taskId),
                    [site]
                )
            );
            return false;
        }

        var copy = copies[0];
        var uiFolder = copy.Subform.LayoutSet;
        if (
            string.IsNullOrWhiteSpace(uiFolder)
            || uiFolder.IndexOfAny(['/', '\\']) >= 0
            || uiFolder is "." or ".."
            || !uiFolders.Contains(uiFolder)
        )
        {
            run.Report(
                Finding.Manual(
                    "pdf.invalidSubformFolder",
                    $"Left subform PDF task '{taskId}' unchanged, because the Subform component '{componentId}' in "
                        + $"ui/{taskId} has layoutSet '{uiFolder}', which is not a UI folder. {SubformManualFix(taskId)}",
                    [site]
                )
            );
            return false;
        }

        FolderState? folderState = null;
        if (
            settingsByFolder.TryGetValue(uiFolder, out var settingsFile)
            && !folderStates.TryGetValue(uiFolder, out folderState)
        )
        {
            if (!new V9UiSettingsParser(settingsFile.Document).TryParse(out var parsedSettings, out _))
            {
                run.Report(
                    Finding.Manual(
                        "pdf.unreadableSubformSettings",
                        $"Left subform PDF task '{taskId}' unchanged because ui/{uiFolder}/Settings.json is "
                            + "unreadable or contains ambiguous declarations. Correct the settings and run the "
                            + "upgrade again.",
                        [site, TaskSettingsEvidence(uiFolder, "defaultDataType")]
                    )
                );
                return false;
            }

            folderState = new FolderState(settingsFile, parsedSettings);
            folderStates.Add(uiFolder, folderState);
        }

        writeV8.RemoveSubformComponentId(item.Entry);
        writeV8.RemoveSubformDataTypeId(item.Entry);
        writeV9.SetSubformUiFolder(item.Entry, uiFolder);
        new V9LayoutWriter(copy.Page.Edit).RemoveComponent(copy.Component);

        var addedType = false;
        string? addedDefaultDataType = null;
        var dataTypeId = item.V8Config.DataTypeId;
        if (folderState is not null)
        {
            var settingsWriter = new V9UiSettingsWriter(folderState.File.Edit);
            if (!folderState.MarkedSubform && folderState.Parsed.Type is null)
            {
                settingsWriter.SetType(SubformType);
                folderState.MarkedSubform = true;
                addedType = true;
            }

            var hasDefaultDataType =
                folderState.Parsed.DefaultDataType is not null || folderState.AssignedDataType is not null;
            var currentDefaultDataType =
                folderState.AssignedDataType
                ?? (
                    string.IsNullOrWhiteSpace(folderState.Parsed.DefaultDataType)
                        ? null
                        : folderState.Parsed.DefaultDataType
                );

            if (!hasDefaultDataType && dataTypeId is not null)
            {
                settingsWriter.SetDefaultDataType(dataTypeId);
                folderState.AssignedDataType = dataTypeId;
                addedDefaultDataType = dataTypeId;
            }
            else if (currentDefaultDataType is null || (dataTypeId is not null && currentDefaultDataType != dataTypeId))
            {
                run.Report(DataTypeConflict(processPath, taskId, dataTypeId, uiFolder, currentDefaultDataType));
            }
        }
        else
        {
            run.Report(DataTypeConflict(processPath, taskId, dataTypeId, uiFolder, null));
        }

        var added = new List<string>(2);
        if (addedType)
            added.Add("\"type\": \"subform\"");
        if (addedDefaultDataType is { } model)
            added.Add($"\"defaultDataType\": \"{model}\"");

        var message =
            $"Subform PDF task '{taskId}' now names the subform's UI folder '{uiFolder}' in {UiFolderName}, instead "
            + $"of the Subform component '{componentId}' in {ComponentIdName} and the data type in {DataTypeIdName}. "
            + "The data type is the folder's defaultDataType."
            + (added.Count == 0 ? "" : $" Added {string.Join(" and ", added)} to ui/{uiFolder}/Settings.json.")
            + $" Removed the Subform component from ui/{taskId}, which v9 does not use.";

        run.Report(
            Finding.Changed(
                "pdf.updatedSubformTask",
                message,
                [site, TaskSettingsEvidence(uiFolder, "defaultDataType")]
            )
        );
        return true;
    }

    private static Finding DataTypeConflict(
        AppPath processPath,
        string taskId,
        string? dataTypeId,
        string uiFolder,
        string? defaultDataType
    ) =>
        Finding.Manual(
            "pdf.reviewSubformDataType",
            $"Subform PDF task '{taskId}' had "
                + (
                    string.IsNullOrEmpty(dataTypeId)
                        ? $"no {DataTypeIdName}, and"
                        : $"{DataTypeIdName} '{dataTypeId}', but"
                )
                + $" ui/{uiFolder}/Settings.json has "
                + (defaultDataType is null ? "no defaultDataType" : $"defaultDataType '{defaultDataType}'")
                + ". In v9 the task creates a PDF for each data element of the folder's defaultDataType, so set it to the "
                + "subform's data type.",
            [new Evidence(processPath, 0, taskId), TaskSettingsEvidence(uiFolder, "defaultDataType")]
        );

    private static Evidence Site(AppPath processPath, SubformTask task) =>
        new(processPath, task.Entry.Range.Start.Line, task.Task.Id);

    private static Evidence TaskSettingsEvidence(string folder, string symbol) =>
        new(
            AppPath.TryParse(AppPaths.TaskSettings(folder), out var path) ? path : AppPath.Parse(AppPaths.Ui),
            0,
            symbol
        );

    private static string SubformManualFix(string taskId) =>
        $"In its subformPdfConfig, replace {ComponentIdName} and {DataTypeIdName} with "
        + $"<altinn:{UiFolderName}>, naming the UI folder of the subform, and remove the Subform component "
        + $"from ui/{taskId}, which v9 does not use.";

    private static string? UiFolderOf(AppPath path)
    {
        var prefix = AppPaths.Ui + "/";
        if (!path.Value.StartsWith(prefix, StringComparison.Ordinal))
            return null;
        var rest = path.Value[prefix.Length..];
        var slash = rest.IndexOf('/');
        return slash > 0 ? rest[..slash] : null;
    }

    // The task folder of a page at App/ui/<folder>/layouts/<file>.json.
    private static string? TaskLayoutFolderOf(AppPath path)
    {
        var parts = path.Value.Split('/');
        return parts.Length == 5 && parts[0] == "App" && parts[1] == "ui" && parts[3] == AppPaths.LayoutsFolderName
            ? parts[2]
            : null;
    }
}
