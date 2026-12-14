using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using Altinn.Studio.Cli.Upgrade.v8Tov9.LayoutSetsMigration;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Deals with the pages in service tasks' UI folders, which v9 shows, read-only, from the moment the process
/// reaches the task until the next task shows.
///
/// For a PDF task, Altinn Studio Designer lists a page, <c>ServiceTask</c>, in the folder's <c>pages.order</c>: a
/// "something went wrong" message with retry and back buttons, which users would see on every PDF run. A page that
/// is exactly what Altinn Studio generated, ignoring property order and formatting, leaves <c>pages.order</c> and
/// its layout file is deleted, in any service task's folder; <c>pdfLayoutName</c> stays. So does a page with no
/// components, which would show users an empty page, such as one that held only the Subform component copy the
/// subform PDF task step removes.
///
/// In v8 the process stopped on a service task only when the task failed, so the pages a subform PDF task lists, and
/// those a PDF task with a <c>pdfLayoutName</c> lists besides it, showed only then: neither task rendered them into
/// its PDF. They leave <c>pages.order</c> too, and keep their layout files. Any other page a service task's folder
/// lists is kept, with a to-do, since only the developer knows whether it is meant for users waiting on the task, or,
/// for a PDF task without a <c>pdfLayoutName</c>, whether it was the PDF. A folder left with only its settings,
/// listing no page and naming no <c>pdfLayoutName</c>, is removed, since the app reads nothing from it.
///
/// A task counts as a service task when it is a <c>serviceTask</c> element, as Altinn Studio writes them, or has
/// the type of one of the app library's service tasks. Runs after the layout migrations and the layout-set
/// conversion, so a task's folder is <c>ui/&lt;taskId&gt;</c>, and after the subform PDF task step, which leaves
/// out the Subform component copy those tasks no longer use.
/// </summary>
internal static class ServiceTaskPageMigration
{
    internal const string PdfTaskType = "pdf";
    private const string SubformPdfTaskType = "subformPdf";
    private const string ShownWhileRunning =
        "In v9 a service task shows the pages in its pages.order, read-only, from the moment the process reaches it "
        + "until the next task shows.";
    private static readonly XNamespace _altinnNs = FormsProcess.AltinnNamespace;

    private static readonly JsonDocumentOptions _documentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        AllowDuplicateProperties = false,
    };

    private static readonly JsonReaderOptions _readerOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions _serializerOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// The page Altinn Studio Designer generates for a v8 PDF task. It wrote a <c>Header</c> until August 2026,
    /// which the layout migrations, run before this step, rename to <c>Heading</c>.
    /// </summary>
    private static readonly JsonArray _generatedPage = Components(
        """
        [
          { "size": "L", "id": "service-task-title", "type": "Heading", "textResourceBindings": { "title": "service_task_custom_pdf_default.title" } },
          { "id": "service-task-body", "type": "Paragraph", "textResourceBindings": { "title": "service_task_custom_pdf_default.body" } },
          { "id": "service-task-help-text", "type": "Paragraph", "textResourceBindings": { "title": "service_task_custom_pdf_default.help_text" } },
          { "id": "service-task-button-group", "type": "ButtonGroup", "children": ["service-task-retry-button", "service-task-back-button"] },
          { "id": "service-task-retry-button", "type": "Button", "textResourceBindings": { "title": "service_task_custom_pdf_default.retry_button" } },
          { "id": "service-task-back-button", "type": "ActionButton", "textResourceBindings": { "title": "service_task_custom_pdf_default.back_button" }, "action": "reject", "buttonStyle": "secondary" }
        ]
        """
    );

    /// <summary>
    /// Runs the migration. A warning names each page and folder removed; a to-do names the pages a service task's
    /// folder still lists, or settings that could not be read. No messages means no service task lists a page.
    /// </summary>
    public static async Task<MigrationResult> Plan(UpgradeApp files)
    {
        var builder = new MigrationResultBuilder();

        var processFile = UpgradeApp.Find(files.Root, AppPaths.Process);
        if (processFile is null)
            return builder.Build();

        if (!AppFile.TryDecodeUtf8(await File.ReadAllBytesAsync(processFile), out var processText))
        {
            builder.Findings.Add(UnreadableProcess("invalid UTF-8"));
            return builder.Build();
        }

        List<(string TaskId, string? TaskType)> tasks;
        try
        {
            tasks = ServiceTasks(XDocument.Parse(processText.Text)).ToList();
        }
        catch (XmlException ex)
        {
            builder.Findings.Add(UnreadableProcess(ex.Message));
            return builder.Build();
        }

        if (tasks.Count == 0)
            return builder.Build();

        var uiPath = UpgradeApp.UiDirectory(files.Root);
        var layoutSetsFile = Path.Combine(uiPath, AppPaths.LayoutSetsFileName);
        var hasLayoutSets = File.Exists(layoutSetsFile);
        if (hasLayoutSets)
        {
            var document = AppFileText.TryDecode(
                await File.ReadAllBytesAsync(layoutSetsFile),
                out var layoutText,
                out _
            )
                ? V8LayoutSets.Parse(layoutText, out _)
                : null;
            if (
                document is null
                || tasks.Any(t =>
                    !UpgradeApp.IsPlainFolderName(t.TaskId)
                    || document.FirstForTask(t.TaskId) is not null
                    || document.FirstWithId(t.TaskId) is not null
                )
            )
                return WaitForLayouts(tasks);
        }

        foreach (var (taskId, taskType) in tasks)
            await PlanTask(Path.Combine(uiPath, taskId), taskId, taskType, builder);

        // A generated PDF task can have a complete custom layout and no waiting pages.
        // Inspect the ordinary proposal before deciding whether a retained mapping blocks
        // any work. Never apply page edits while the mapping is still in use.
        var proposal = builder.Build();
        return hasLayoutSets && (proposal.HasChanges || proposal.Findings.Count > 0) ? WaitForLayouts(tasks) : proposal;
    }

    private static UpgradeFinding UnreadableProcess(string reason) =>
        UpgradeFinding.Manual(
            "process.unreadableServicePages",
            $"Could not read {AppPaths.ProjectRelative(AppPaths.Process)} ({reason}); skipped the pages of service tasks. Fix the file and "
                + "run the upgrade again.",
            [UpgradeEvidence.File(AppPaths.Process)]
        );

    private static MigrationResult WaitForLayouts(IEnumerable<(string TaskId, string? TaskType)> tasks)
    {
        var taskList = tasks.ToList();
        return new(
            findings:
            [
                UpgradeFinding.Manual(
                    "process.pendingServiceLayouts",
                    $"Left the pages of service task(s) [{string.Join(", ", taskList.Select(t => t.TaskId))}] unchanged, "
                        + "because layout-sets.json is still there. Resolve what kept it, then run the upgrade again.",
                    [
                        new(AppPaths.LayoutSets, 0, "sets"),
                        .. taskList.Select(t => new UpgradeEvidence(AppPaths.Process, 0, t.TaskId)),
                    ]
                ),
            ]
        );
    }

    private static IEnumerable<(string TaskId, string? TaskType)> ServiceTasks(XDocument doc)
    {
        foreach (var process in doc.Root?.Elements().Where(e => e.Name.LocalName == "process") ?? [])
        {
            foreach (var task in process.Elements())
            {
                var taskType = task.Elements()
                    .FirstOrDefault(e => e.Name.LocalName == "extensionElements")
                    ?.Element(_altinnNs + "taskExtension")
                    ?.Element(_altinnNs + "taskType")
                    ?.Value;
                if (
                    (
                        task.Name.LocalName == "serviceTask"
                        || (taskType is not null && V9BuiltInTaskTypes.ServiceTasks.Contains(taskType))
                    ) && task.Attribute("id")?.Value is { } taskId
                )
                    yield return (taskId, taskType);
            }
        }
    }

    private static async Task PlanTask(string folder, string taskId, string? taskType, MigrationResultBuilder builder)
    {
        var settingsFile = Path.Combine(folder, AppPaths.TaskSettingsFileName);
        if (!File.Exists(settingsFile))
            return;

        var site = new UpgradeEvidence(
            UpgradeApp.IsPlainFolderName(taskId) && !taskId.Contains(':') ? AppPaths.TaskSettings(taskId) : AppPaths.Ui,
            0,
            "pages.order"
        );
        var displaySettings = $"{AppPaths.ProjectRelative(AppPaths.Ui)}/{taskId}/{AppPaths.TaskSettingsFileName}";
        var original = await File.ReadAllBytesAsync(settingsFile);
        if (!AppFile.TryDecodeUtf8(original, out var decoded))
        {
            Unreadable("invalid UTF-8");
            return;
        }

        var text = decoded.Text;
        JsonObject settings;
        try
        {
            if (JsonNode.Parse(text, documentOptions: _documentOptions) is not JsonObject parsed)
            {
                Unreadable("it is not a JSON object");
                return;
            }
            settings = parsed;
        }
        catch (JsonException ex)
        {
            Unreadable(ex.Message);
            return;
        }

        void Unreadable(string reason) =>
            builder.Findings.Add(
                UpgradeFinding.Manual(
                    "process.unreadableServiceSettings",
                    $"Could not read {displaySettings} of service task '{taskId}' ({reason}). {ShownWhileRunning} "
                        + "Keep the pages it lists only if they are meant for users waiting on the task"
                        + (taskType == PdfTaskType ? ", and keep pdfLayoutName." : "."),
                    [site]
                )
            );

        var pages = settings["pages"] as JsonObject;
        var groupPages = (pages?["groups"] as JsonArray)
            ?.OfType<JsonObject>()
            .SelectMany(group => group["order"] as JsonArray ?? [])
            .Select(StringValue)
            .OfType<string>()
            .ToList();
        var order = (pages?["order"] as JsonArray)?.Select(StringValue).OfType<string>().ToList() ?? [];
        var pdfLayoutName = StringValue(pages?["pdfLayoutName"]);
        // A page in a group still has a live reference after rewriting pages.order. Leave
        // both the file and its order entry for review, including on a PDF service task.
        var candidates = order
            .Distinct(StringComparer.Ordinal)
            .Where(page =>
                !string.Equals(page, pdfLayoutName, StringComparison.OrdinalIgnoreCase)
                && groupPages?.Contains(page, StringComparer.OrdinalIgnoreCase) != true
            )
            .ToList();
        var removable = candidates.Select(page => RemovablePage(folder, page)).OfType<PageRemoval>().ToList();
        var removed = removable.Select(page => page.Name).ToList();
        var failurePages =
            taskType == SubformPdfTaskType || (taskType == PdfTaskType && pdfLayoutName is not null)
                ? candidates.Except(removed, StringComparer.Ordinal).ToList()
                : [];
        var leaving = removed.Concat(failurePages).ToList();
        var listed = order
            .Where(page => !leaving.Contains(page, StringComparer.Ordinal))
            .Concat(groupPages ?? [])
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var updated = leaving.Count == 0 ? null : WithoutPages(text, settings, leaving);
        if (leaving.Count > 0 && updated is null)
            listed = [.. leaving, .. listed];

        // Decide between replacing and deleting settings from the same input revision.
        bool retire = listed.Count == 0 && pdfLayoutName is null && HoldsOnlySettings(folder, removed);
        if (retire)
            builder.Edits.Add(WorkspaceEdit.Delete(settingsFile, original));
        else if (updated is not null)
            builder.Edits.Add(AppFile.ReplaceSource(settingsFile, original, updated));

        if (updated is not null)
        {
            foreach (var (page, empty, deletion) in removable)
            {
                builder.Edits.Add(deletion);
                builder.Findings.Add(
                    UpgradeFinding.Warning(
                        empty ? "process.removedEmptyPage" : "process.removedGeneratedPage",
                        $"Removed {(empty ? $"the empty page '{page}'" : $"the page '{page}' Altinn Studio generated")} in ui/{taskId}, from pages.order and layouts/{page}.json. In v9 a "
                            + "service task shows the pages in its pages.order while it runs, so "
                            + $"{TaskName(taskId, taskType)} would have shown it every time it runs. The app shows its "
                            + "own waiting view instead"
                            + (taskType == PdfTaskType ? ", and the PDF is unchanged." : "."),
                        [site]
                    )
                );
            }

            if (failurePages.Count > 0)
                builder.Findings.Add(
                    UpgradeFinding.Warning(
                        "process.unlistedFailurePages",
                        $"Took the page(s) [{string.Join(", ", failurePages)}] out of pages.order in ui/{taskId} and "
                            + $"kept their layout files. In v8 {TaskName(taskId, taskType)} showed them only when it "
                            + "failed, but v9 shows the pages in pages.order while the task runs, and its own view when "
                            + "it fails. List a page again only if it is meant for users waiting on the task"
                            + (taskType == PdfTaskType ? ". The PDF is unchanged." : "."),
                        [site]
                    )
                );
        }

        if (listed.Count > 0)
        {
            var isPdf = taskType == PdfTaskType;
            builder.Findings.Add(
                UpgradeFinding.Manual(
                    isPdf ? "process.reviewPdfPages" : "process.reviewServicePages",
                    isPdf
                        ? $"PDF task '{taskId}' lists the page(s) [{string.Join(", ", listed)}] in {displaySettings}. "
                            + $"{ShownWhileRunning} They are not part of the PDF. Remove them from pages.order (keep "
                            + "pdfLayoutName) unless they are meant for users waiting for the PDF."
                        : $"{TaskName(taskId, taskType)} lists the page(s) [{string.Join(", ", listed)}] in "
                            + $"{displaySettings}. {ShownWhileRunning} Keep them only if they are meant for users waiting "
                            + "on the task; otherwise empty pages.order.",
                    [site]
                )
            );
            return;
        }

        if (retire)
        {
            builder.Edits.Add(WorkspaceEdit.DeleteDirectory(folder, recursive: true));
            builder.Findings.Add(
                UpgradeFinding.Warning(
                    "process.removedServiceFolder",
                    $"Removed ui/{taskId}, which held only its settings and listed no page, so the app read nothing from "
                        + $"it. {TaskName(taskId, taskType)} shows the app's own waiting view while it runs.",
                    [site]
                )
            );
        }
    }

    private static string TaskName(string taskId, string? taskType) =>
        taskType switch
        {
            PdfTaskType => $"PDF task '{taskId}'",
            null => $"Service task '{taskId}'",
            _ => $"Service task '{taskId}' ({taskType})",
        };

    /// <summary>Whether the folder will hold only its settings after removing the planned pages.</summary>
    private static bool HoldsOnlySettings(string folder, List<string> removed)
    {
        var retiring = removed
            .Select(page => Path.Combine(AppPaths.LayoutsFolderName, $"{page}.json"))
            .ToHashSet(StringComparer.Ordinal);
        retiring.Add(AppPaths.TaskSettingsFileName);
        return Directory
            .EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .All(file => retiring.Contains(Path.GetRelativePath(folder, file)));
    }

    private sealed record PageRemoval(string Name, bool Empty, WorkspaceEdit Deletion);

    private static PageRemoval? RemovablePage(string folder, string name)
    {
        var layoutFile = Path.Combine(folder, AppPaths.LayoutsFolderName, $"{name}.json");
        if (!File.Exists(layoutFile))
            return null;

        var bytes = File.ReadAllBytes(layoutFile);
        if (!AppFile.TryDecodeUtf8(bytes, out var decoded))
            return null;

        try
        {
            if (
                JsonNode.Parse(decoded.Text, documentOptions: _documentOptions) is JsonObject root
                && root.All(property => property.Key is "$schema" or "data")
                && root["data"] is JsonObject { Count: 1 } data
                && data["layout"] is JsonArray layout
                && (layout.Count == 0 || JsonNode.DeepEquals(layout, _generatedPage))
            )
                return new(name, layout.Count == 0, WorkspaceEdit.Delete(layoutFile, bytes));
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The settings text with <paramref name="removed"/> taken out of the <c>pages.order</c> array, which is
    /// rewritten on one line, leaving the rest of the file as it was. Null unless the result is exactly the same
    /// JSON without those pages.
    /// </summary>
    private static string? WithoutPages(string text, JsonObject settings, IReadOnlyCollection<string> removed)
    {
        var expected = settings.DeepClone();
        if (expected["pages"]?["order"] is not JsonArray order)
            return null;
        foreach (var entry in order.Where(entry => StringValue(entry) is { } page && removed.Contains(page)).ToList())
            order.Remove(entry);

        var bytes = Encoding.UTF8.GetBytes(text);
        if (OrderSpan(bytes) is not var (start, end))
            return null;

        var result =
            Encoding.UTF8.GetString(bytes.AsSpan(0, start))
            + $"[{string.Join(", ", order.Select(entry => entry?.ToJsonString(_serializerOptions) ?? "null"))}]"
            + Encoding.UTF8.GetString(bytes.AsSpan(end));
        try
        {
            return JsonNode.DeepEquals(JsonNode.Parse(result, documentOptions: _documentOptions), expected)
                ? result
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The byte range of the <c>pages.order</c> array in the settings, or null if it has none.</summary>
    private static (int Start, int End)? OrderSpan(byte[] bytes)
    {
        var reader = new Utf8JsonReader(bytes, _readerOptions);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            return null;

        (int, int)? span = null;
        while (FindProperty(ref reader, "pages") && reader.Read() && reader.TokenType == JsonTokenType.StartObject)
        {
            while (FindProperty(ref reader, "order") && reader.Read())
            {
                if (reader.TokenType != JsonTokenType.StartArray || span is not null)
                    return null;
                var start = (int)reader.TokenStartIndex;
                reader.Skip();
                span = (start, (int)reader.TokenStartIndex + 1);
            }
        }

        return span;
    }

    /// <summary>
    /// Reads to the next property of the current object named <paramref name="name"/>, skipping the values of
    /// the others. False at the end of the object.
    /// </summary>
    private static bool FindProperty(ref Utf8JsonReader reader, string name)
    {
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals(name))
                return true;
            reader.Read();
            reader.Skip();
        }

        return false;
    }

    private static JsonArray Components(string json) =>
        JsonNode.Parse(json) as JsonArray ?? throw new InvalidOperationException("Not a JSON array.");

    private static string? StringValue(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
