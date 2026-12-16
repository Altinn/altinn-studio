using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Deals with the pages in service tasks' UI folders, which v9 shows, read-only, from the moment the process reaches
/// the task until the next task shows.
/// </summary>
/// <remarks>
/// Removes pages that are empty or match the default error page Altinn Studio Designer generated for v8 PDF tasks,
/// takes failure-only pages out of <c>pages.order</c> for <c>subformPdf</c> tasks and <c>pdf</c> tasks that name a
/// <c>pdfLayoutName</c>, deletes folders left with only their settings and no listed pages or <c>pdfLayoutName</c>, and
/// leaves any remaining listed pages for a person to review.
/// </remarks>
internal sealed class ServiceTaskPages : IMigration
{
    private const string PdfTaskType = "pdf";
    private const string SubformPdfTaskType = "subformPdf";
    private const string ShownWhileRunning =
        "In v9 a service task shows the pages in its pages.order, read-only, from the moment the process reaches it "
        + "until the next task shows.";

    // The page Altinn Studio Designer generates for a v8 PDF task, after Headings renames Header to Heading.
    private static readonly FormsLayoutDocument _generatedPage = ParseGeneratedPage();

    public string Id => "app.serviceTaskPages";
    public string Name => "Service task pages";
    public string CleanMessage => "No service task lists a page";

    public void Define(MigrationBuilder migration)
    {
        var process = migration.Reads(FormsAppFiles.Process);
        var layoutSets = migration.Reads(FormsAppFiles.LayoutSets);
        var settings = migration.Edits(FormsAppFiles.UiFolderSettings);
        var layouts = migration.Edits(FormsAppFiles.Layouts);
        var uiFiles = migration.Reads(FormsAppFiles.UiFolderFiles);
        migration.Runs(run =>
        {
            if (run.Read(process) is not { } processFile)
                return;

            var tasks = ServiceTasks(processFile.Document);
            if (tasks.Count == 0)
                return;

            var mapping = run.Read(layoutSets);
            if (mapping is not null && MappingTouchesAnyTask(mapping.Document, tasks))
            {
                ReportPendingLayouts(run, mapping.Path, processFile.Path, tasks);
                return;
            }

            var settingsFiles = run.Open(settings);
            var layoutFiles = run.Open(layouts);
            var rawUiFiles = run.Read(uiFiles);

            var settingsByFolder = settingsFiles.ToDictionary(
                file => UiFolderOf(file.Path) ?? string.Empty,
                StringComparer.Ordinal
            );
            var layoutsByPath = layoutFiles.ToDictionary(file => file.Path.Value, StringComparer.Ordinal);
            var filesByFolder = GroupFilesByFolder(rawUiFiles, settingsFiles, layoutFiles);

            var plans = new List<TaskPlan>();
            foreach (var task in tasks)
            {
                run.Token.ThrowIfCancellationRequested();
                if (PlanTask(task, settingsByFolder, layoutsByPath, filesByFolder) is { } plan)
                    plans.Add(plan);
            }

            if (mapping is not null && plans.Count > 0)
            {
                ReportPendingLayouts(run, mapping.Path, processFile.Path, tasks);
                return;
            }

            foreach (var plan in plans)
                ApplyPlan(run, plan);
        });
    }

    private sealed record ServiceTask(string Id, string? TaskType);

    private sealed record RemovablePage(string Name, bool Empty, OpenFile<FormsLayoutDocument> File);

    private sealed record TaskPlan(
        ServiceTask Task,
        OpenFile<FormsUiSettingsDocument> SettingsFile,
        Evidence Site,
        bool UnreadableSettings,
        string? UnreadableReason,
        List<RemovablePage> Removable,
        List<string> FailurePages,
        List<string> RemainingOrder,
        List<string> Listed,
        bool Retire
    );

    private static List<ServiceTask> ServiceTasks(FormsProcessDocument document)
    {
        var v8 = new V8ProcessParser(document);
        var result = new List<ServiceTask>();
        foreach (var entry in document.Tasks)
        {
            if (!v8.TryParse(entry, out var task, out _))
                continue;

            if (
                task.Element == ProcessTaskElement.ServiceTask
                || (task.TaskType is not null && V9BuiltInTaskTypes.ServiceTasks.Contains(task.TaskType))
            )
            {
                result.Add(new ServiceTask(task.Id, task.TaskType));
            }
        }
        return result;
    }

    private static bool MappingTouchesAnyTask(FormsLayoutSetsDocument document, List<ServiceTask> tasks)
    {
        var parser = new V8LayoutSetsParser(document);
        var sets = new List<V8LayoutSet>();
        foreach (var entry in document.Sets)
        {
            if (!parser.TryParse(entry, out var set, out _))
                return true;
            sets.Add(set);
        }

        foreach (var task in tasks)
        {
            if (!IsPlainFolderName(task.Id))
                return true;
            if (sets.Exists(set => set.Id == task.Id || set.Tasks.Contains(task.Id, StringComparer.Ordinal)))
                return true;
        }
        return false;
    }

    private static void ReportPendingLayouts(
        MigrationRun run,
        AppPath layoutSetsPath,
        AppPath processPath,
        List<ServiceTask> tasks
    ) =>
        run.Report(
            Finding.Manual(
                "process.pendingServiceLayouts",
                $"Left the pages of service task(s) [{string.Join(", ", tasks.Select(t => t.Id))}] unchanged, "
                    + "because layout-sets.json is still there. Resolve what kept it, then run the upgrade again.",
                [new Evidence(layoutSetsPath, 0, "sets"), .. tasks.Select(t => new Evidence(processPath, 0, t.Id))]
            )
        );

    private static TaskPlan? PlanTask(
        ServiceTask task,
        Dictionary<string, OpenFile<FormsUiSettingsDocument>> settingsByFolder,
        Dictionary<string, OpenFile<FormsLayoutDocument>> layoutsByPath,
        Dictionary<string, HashSet<string>> filesByFolder
    )
    {
        if (!settingsByFolder.TryGetValue(task.Id, out var settingsFile))
            return null;

        var site = new Evidence(settingsFile.Path, 0, "pages.order");
        if (!new V9UiSettingsParser(settingsFile.Document).TryParsePages(out var pages, out var problem))
        {
            return new TaskPlan(
                task,
                settingsFile,
                site,
                UnreadableSettings: true,
                UnreadableReason: $"{problem.Path} ({problem.Kind})",
                Removable: [],
                FailurePages: [],
                RemainingOrder: [],
                Listed: [],
                Retire: false
            );
        }

        var order = pages?.Order ?? [];
        var groupPages = pages?.Groups?.SelectMany(group => group).ToList() ?? [];
        var pdfLayoutName = pages?.PdfLayoutName;

        // A page in a group still has a live reference after rewriting pages.order. Leave both the file and its
        // order entry for review, including on a PDF service task.
        var candidates = order
            .Distinct(StringComparer.Ordinal)
            .Where(page =>
                !string.Equals(page, pdfLayoutName, StringComparison.OrdinalIgnoreCase)
                && !groupPages.Contains(page, StringComparer.OrdinalIgnoreCase)
            )
            .ToList();

        var removable = new List<RemovablePage>();
        foreach (var page in candidates)
        {
            var layoutPath = $"{AppPaths.Ui}/{task.Id}/{AppPaths.LayoutsFolderName}/{page}.json";
            if (
                layoutsByPath.TryGetValue(layoutPath, out var layoutFile)
                && layoutFile.Document.HasOnlyLayout
                && (layoutFile.Document.Components.Count == 0 || layoutFile.Document.LayoutEquals(_generatedPage))
            )
            {
                removable.Add(new RemovablePage(page, layoutFile.Document.Components.Count == 0, layoutFile));
            }
        }

        var removed = removable.Select(page => page.Name).ToHashSet(StringComparer.Ordinal);
        var failurePages =
            task.TaskType == SubformPdfTaskType || (task.TaskType == PdfTaskType && pdfLayoutName is not null)
                ? candidates.Where(page => !removed.Contains(page)).ToList()
                : [];
        var leaving = removed.Concat(failurePages).ToHashSet(StringComparer.Ordinal);
        var remainingOrder = order.Where(page => !leaving.Contains(page)).ToList();
        var listed = remainingOrder.Concat(groupPages).Distinct(StringComparer.Ordinal).ToList();
        var retire =
            listed.Count == 0 && pdfLayoutName is null && HoldsOnlySettingsAndRemoved(task.Id, removed, filesByFolder);

        if (leaving.Count == 0 && listed.Count == 0 && !retire)
            return null;

        return new TaskPlan(
            task,
            settingsFile,
            site,
            UnreadableSettings: false,
            UnreadableReason: null,
            removable,
            failurePages,
            remainingOrder,
            listed,
            retire
        );
    }

    private static void ApplyPlan(MigrationRun run, TaskPlan plan)
    {
        var taskId = plan.Task.Id;
        var taskType = plan.Task.TaskType;
        var displaySettings = $"{AppPaths.ProjectRelative(AppPaths.Ui)}/{taskId}/{AppPaths.TaskSettingsFileName}";

        if (plan.UnreadableSettings)
        {
            run.Report(
                Finding.Manual(
                    "process.unreadableServiceSettings",
                    $"Could not read {displaySettings} of service task '{taskId}' ({plan.UnreadableReason}). "
                        + $"{ShownWhileRunning} Keep the pages it lists only if they are meant for users waiting on the task"
                        + (taskType == PdfTaskType ? ", and keep pdfLayoutName." : "."),
                    [plan.Site]
                )
            );
            return;
        }

        if (plan.Retire)
            run.Delete(plan.SettingsFile);
        else if (plan.Removable.Count > 0 || plan.FailurePages.Count > 0)
            new V9UiSettingsWriter(plan.SettingsFile.Edit).SetPageOrder(plan.RemainingOrder);

        foreach (var page in plan.Removable)
        {
            run.Delete(page.File);
            run.Report(
                Finding.Changed(
                    page.Empty ? "process.removedEmptyPage" : "process.removedGeneratedPage",
                    $"Removed {(page.Empty ? $"the empty page '{page.Name}'" : $"the page '{page.Name}' Altinn Studio generated")} "
                        + $"in ui/{taskId}, from pages.order and layouts/{page.Name}.json. In v9 a service task shows "
                        + $"the pages in its pages.order while it runs, so {TaskName(taskId, taskType)} would have "
                        + "shown it every time it runs. The app shows its own waiting view instead"
                        + (taskType == PdfTaskType ? ", and the PDF is unchanged." : "."),
                    [plan.Site]
                )
            );
        }

        if (plan.FailurePages.Count > 0)
        {
            run.Report(
                Finding.Changed(
                    "process.unlistedFailurePages",
                    $"Took the page(s) [{string.Join(", ", plan.FailurePages)}] out of pages.order in ui/{taskId} and "
                        + $"kept their layout files. In v8 {TaskName(taskId, taskType)} showed them only when it "
                        + "failed, but v9 shows the pages in pages.order while the task runs, and its own view when "
                        + "it fails. List a page again only if it is meant for users waiting on the task"
                        + (taskType == PdfTaskType ? ". The PDF is unchanged." : "."),
                    [plan.Site]
                )
            );
        }

        if (plan.Listed.Count > 0)
        {
            var isPdf = taskType == PdfTaskType;
            run.Report(
                Finding.Manual(
                    isPdf ? "process.reviewPdfPages" : "process.reviewServicePages",
                    isPdf
                        ? $"PDF task '{taskId}' lists the page(s) [{string.Join(", ", plan.Listed)}] in {displaySettings}. "
                            + $"{ShownWhileRunning} They are not part of the PDF. Remove them from pages.order (keep "
                            + "pdfLayoutName) unless they are meant for users waiting for the PDF."
                        : $"{TaskName(taskId, taskType)} lists the page(s) [{string.Join(", ", plan.Listed)}] in "
                            + $"{displaySettings}. {ShownWhileRunning} Keep them only if they are meant for users waiting "
                            + "on the task; otherwise empty pages.order.",
                    [plan.Site]
                )
            );
            return;
        }

        if (plan.Retire)
        {
            run.Report(
                Finding.Changed(
                    "process.removedServiceFolder",
                    $"Removed ui/{taskId}, which held only its settings and listed no page, so the app read nothing from "
                        + $"it. {TaskName(taskId, taskType)} shows the app's own waiting view while it runs.",
                    [plan.Site]
                )
            );
        }
    }

    private static bool HoldsOnlySettingsAndRemoved(
        string taskId,
        HashSet<string> removed,
        Dictionary<string, HashSet<string>> filesByFolder
    )
    {
        if (!filesByFolder.TryGetValue(taskId, out var files))
            return true;

        var retiring = new HashSet<string>(StringComparer.Ordinal)
        {
            $"{AppPaths.Ui}/{taskId}/{AppPaths.TaskSettingsFileName}",
        };
        foreach (var page in removed)
            retiring.Add($"{AppPaths.Ui}/{taskId}/{AppPaths.LayoutsFolderName}/{page}.json");

        return files.All(retiring.Contains);
    }

    private static Dictionary<string, HashSet<string>> GroupFilesByFolder(
        ValueList<RawSource> rawFiles,
        ValueList<OpenFile<FormsUiSettingsDocument>> settingsFiles,
        ValueList<OpenFile<FormsLayoutDocument>> layoutFiles
    )
    {
        var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        void Add(AppPath path)
        {
            if (UiFolderOf(path) is not { } folder)
                return;
            if (!result.TryGetValue(folder, out var set))
            {
                set = new HashSet<string>(StringComparer.Ordinal);
                result.Add(folder, set);
            }
            set.Add(path.Value);
        }

        foreach (var file in rawFiles)
            Add(file.Path);
        foreach (var file in settingsFiles)
            Add(file.Path);
        foreach (var file in layoutFiles)
            Add(file.Path);
        return result;
    }

    private static string TaskName(string taskId, string? taskType) =>
        taskType switch
        {
            PdfTaskType => $"PDF task '{taskId}'",
            null => $"Service task '{taskId}'",
            _ => $"Service task '{taskId}' ({taskType})",
        };

    private static string? UiFolderOf(AppPath path)
    {
        var prefix = AppPaths.Ui + "/";
        if (!path.Value.StartsWith(prefix, StringComparison.Ordinal))
            return null;
        var rest = path.Value[prefix.Length..];
        var slash = rest.IndexOf('/');
        return slash > 0 ? rest[..slash] : null;
    }

    private static bool IsPlainFolderName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name is not "." and not ".." && name.IndexOfAny(['/', '\\']) < 0;

    private static FormsLayoutDocument ParseGeneratedPage()
    {
        const string json = """
            {
              "data": {
                "layout": [
                  { "size": "L", "id": "service-task-title", "type": "Heading", "textResourceBindings": { "title": "service_task_custom_pdf_default.title" } },
                  { "id": "service-task-body", "type": "Paragraph", "textResourceBindings": { "title": "service_task_custom_pdf_default.body" } },
                  { "id": "service-task-help-text", "type": "Paragraph", "textResourceBindings": { "title": "service_task_custom_pdf_default.help_text" } },
                  { "id": "service-task-button-group", "type": "ButtonGroup", "children": ["service-task-retry-button", "service-task-back-button"] },
                  { "id": "service-task-retry-button", "type": "Button", "textResourceBindings": { "title": "service_task_custom_pdf_default.retry_button" } },
                  { "id": "service-task-back-button", "type": "ActionButton", "textResourceBindings": { "title": "service_task_custom_pdf_default.back_button" }, "action": "reject", "buttonStyle": "secondary" }
                ]
              }
            }
            """;
        if (!FormsLayoutDocument.TryParse(TextContent.From(json), out var document, out _))
            throw new InvalidOperationException("Built-in generated page template is not valid JSON.");
        return document;
    }
}
