using System.Xml;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.PdfServiceTaskMigration;

internal enum PdfSourceDisposition
{
    Removed,
    InvalidSettings,
    ListedPage,
    RetainedLayoutSet,
    Referenced,
    UnsafeEdit,
}

internal readonly record struct PdfSourceChange(PdfSourceDisposition Disposition, string? Reference = null);

/// <summary>
/// Coordinates the migration away from the deprecated <c>enablePdfCreation</c> flag: adds a <c>pdf</c>
/// service task to the process for each task that relied on it, then strips the flag from
/// applicationmetadata.json. See <see cref="PdfMetadataPlan"/> for the legacy semantics.
///
/// A task whose settings name a custom PDF layout (<c>pages.pdfLayoutName</c>) had its legacy PDF
/// rendered from that layout, which a service task in automatic mode (<c>autoPdfTaskIds</c>) ignores.
/// Its service task gets a layout set of its own instead, as Altinn Studio sets up a custom PDF: the PDF
/// layout, with its summaries pointing at the task, and no pages, since v9 shows the pages in
/// <c>pages.order</c> while the task runs. The frontend renders a service task with a UI folder like a data
/// task's own PDF. When the PDF layout refers to other content of the task folder, the service task gets a
/// copy of the whole folder with an empty <c>pages.order</c>, which renders the PDF as before, and a to-do
/// asks for the rest of the conversion. Either way the task's own PDF layout is then unused, and is removed
/// when nothing else needs it (see <see cref="SourcePdfLayoutRemoval"/>).
///
/// v8 made the PDF only when the instance had an element of one of the task's data types. A task gets no PDF
/// service task when nothing creates one (see <see cref="DataElementCreators"/>), and a to-do when the app's code
/// may create one.
/// </summary>
internal sealed class PdfServiceTaskMigrator
{
    private readonly UpgradeApp _files;
    private readonly CSharpSourceScanner _code;

    /// <param name="files">Current documents in the private working tree.</param>
    /// <param name="code">
    /// The app's C# source, on the pristine view (<see cref="CSharpSourceScanner.PristineView"/>), which the v8
    /// compilation binds before the other steps rewrite the code.
    /// </param>
    public PdfServiceTaskMigrator(UpgradeApp files, CSharpSourceScanner code)
    {
        _files = files;
        _code = code;
    }

    // When the target is unavailable, inspect the original pages without constructing task
    // folders, rewriting the process or suggesting that a service task was already installed.
    internal static async Task<IReadOnlyList<UpgradeFinding>> InspectSource(UpgradeApp files, CancellationToken token)
    {
        var metadataFile = await files.Read(AppPaths.Metadata, token);
        if (
            metadataFile is null
            || !metadataFile.TryAsText(out var metadataDoc)
            || FormsApplicationMetadata.Parse(metadataDoc.Text) is not { } metadata
            || PdfMetadataPlan.Create(metadata) is not { } plan
        )
            return [];

        var resolver = new SourceTaskPdfLayoutResolver(new TaskUiSettings(files));
        var findings = new List<UpgradeFinding>();
        foreach (var task in plan.Tasks)
        {
            token.ThrowIfCancellationRequested();
            var source = resolver.Resolve(task.TaskId) switch
            {
                SourceTaskPdfLayout.Custom layout => layout,
                SourceTaskPdfLayout.Unresolved unresolved => unresolved.Source,
                _ => null,
            };
            if (source is null || !PdfTaskUiPlanner.RequiresManualLayoutReview(files, task.TaskId, source))
                continue;

            var settings = source.UiFolder.Combine(AppPaths.TaskSettingsFileName);
            var location = new UpgradeEvidence(resolver.EvidencePath(settings), 0, task.TaskId);
            findings.Add(
                UpgradeFinding.Manual(
                    "pdf.reviewLayout",
                    $"Review the custom PDF layout '{source.PdfLayoutName}' for task '{task.TaskId}'. It cannot be moved automatically to its own service task layout.",
                    [location]
                )
            );
        }
        return findings;
    }

    /// <summary>
    /// Runs the migration. The result carries any warnings, plus a to-do when manual follow-up is
    /// required (e.g. a task that could not be migrated left the legacy flag in place). No warnings and
    /// no to-dos means a clean migration.
    /// </summary>
    public async Task<MigrationResult> Plan(CancellationToken token = default)
    {
        var builder = new MigrationResultBuilder();

        var metadataFile = await _files.Read(AppPaths.Metadata, token);
        if (metadataFile is null)
        {
            // Nothing to migrate and no flag left behind, so no manual follow-up is implied.
            builder.Findings.Add(
                UpgradeFinding.Warning(
                    "pdf.missingMetadata",
                    "Could not find config/applicationmetadata.json; skipped PDF service task migration.",
                    [UpgradeEvidence.File(AppPaths.Metadata)]
                )
            );
            return builder.Build();
        }

        if (!metadataFile.TryAsText(out var metadataDoc))
        {
            builder.Findings.Add(
                UpgradeFinding.Manual(
                    "pdf.invalidMetadataEncoding",
                    "config/applicationmetadata.json is not valid UTF-8 (it may use a legacy encoding such as "
                        + "ISO-8859-1); skipped PDF service task migration. Convert the file to UTF-8 and re-run "
                        + "the upgrade.",
                    [metadataFile.Evidence()]
                )
            );
            return builder.Build();
        }
        var metadata = FormsApplicationMetadata.Parse(metadataDoc.Text);
        if (metadata is null)
        {
            builder.Findings.Add(
                UpgradeFinding.Manual(
                    "pdf.invalidMetadataJson",
                    "config/applicationmetadata.json is not valid JSON; skipped PDF service task "
                        + "migration. Fix the file and re-run the upgrade.",
                    [metadataFile.Evidence()]
                )
            );
            return builder.Build();
        }

        var plan = PdfMetadataPlan.Create(metadata);
        if (plan is null)
        {
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Manual(
                        "metadata.pdfBinding",
                        $"Check enablePdfCreation, appLogic and the task declarations in {AppPaths.ProjectRelative(AppPaths.Metadata)}. The original PDF flags and process were kept.",
                        [metadataFile.Evidence(symbol: "enablePdfCreation")]
                    ),
                ]
            );
        }

        foreach (var id in plan.UnboundModels)
        {
            builder.Findings.Add(
                UpgradeFinding.Warning(
                    "pdf.unboundModel",
                    $"DataType '{id ?? "<unknown>"}' has enablePdfCreation but no taskId; this was a no-op in "
                        + "the legacy backend, so no PDF service task was added.",
                    [metadataFile.Evidence(symbol: "enablePdfCreation")]
                )
            );
        }

        var taskUi = new TaskUiSettings(_files);
        var needsInsertion = plan.Tasks.Count > 0;
        var checkCopies =
            taskUi.UiPath is { } uiPath
            && _files
                .EnumerateDirectories(uiPath)
                .Any(dir => dir.FileName.StartsWith(PdfProcessRewriter.PdfTaskPrefix, _files.PathComparison));
        PdfProcessRewriter? processRewriter = null;
        if (needsInsertion || checkCopies)
            processRewriter = ReadProcess(needsInsertion ? builder : null);
        if (checkCopies && processRewriter is not null)
            ReviewCopiedFolders(processRewriter, taskUi, builder);

        if (needsInsertion)
        {
            if (processRewriter is null)
                return builder.Build();

            var creators = DataElementCreators.Find(taskUi, _code, metadata, processRewriter.Document);
            var (tasks, uncertain, blockedTasks) = PlanPdfTasks(plan.Tasks, creators, taskUi, builder);

            // Decide how each task's PDF must render before changing anything. A task whose legacy PDF
            // came from a custom layout gets a layout set of its own for its PDF service task.
            var layoutResolver = new SourceTaskPdfLayoutResolver(taskUi);
            var pdfTaskUis = new Dictionary<string, (SourceTaskPdfLayout.Custom Source, PdfTaskUi Ui)>(
                StringComparer.Ordinal
            );
            foreach (var (taskId, dataTypeId) in tasks)
            {
                switch (layoutResolver.Resolve(taskId))
                {
                    case SourceTaskPdfLayout.Unresolved unresolved:
                        builder.Findings.Add(unresolved.Finding);
                        blockedTasks.Add(taskId);
                        break;
                    case SourceTaskPdfLayout.Custom custom when processRewriter.HasPdfServiceTaskFor(taskId):
                        // Inserted by an earlier run, which gave it its folder too - unless that run
                        // predates custom PDF layout support and put the task in automatic mode.
                        if (!_files.DirectoryExists(custom.PdfTaskUiFolder))
                        {
                            var sourceFolder = layoutResolver.EvidencePath(custom.UiFolder);
                            var destinationFolder = layoutResolver.DisplayPath(custom.PdfTaskUiFolder);
                            var pdfTaskId = PdfProcessRewriter.PdfTaskIdFor(taskId);
                            builder.Findings.Add(
                                UpgradeFinding.Manual(
                                    "pdf.existingTaskIgnoresLayout",
                                    $"PDF service task '{pdfTaskId}' already exists without a layout set of its own, so it does not "
                                        + $"render the custom layout '{custom.PdfLayoutName}' (pages.pdfLayoutName in "
                                        + $"{sourceFolder.Value}) that task '{taskId}' rendered its PDF from before the "
                                        + $"upgrade. To keep that PDF, give it the layout set Altinn Studio uses for a custom PDF "
                                        + $"({V9MigrationDocs.Pdf}): {destinationFolder} with "
                                        + $"layouts/{custom.PdfLayoutName}.json, whose Summary2 components point at task '{taskId}' with "
                                        + "target.taskId (replace Summary components with Summary2), and a Settings.json with pdfLayoutName "
                                        + $"'{custom.PdfLayoutName}', an empty pages.order and defaultDataType. Then remove autoPdfTaskIds from "
                                        + $"'{pdfTaskId}'.",
                                    [SettingsEvidence(sourceFolder)]
                                )
                            );
                        }
                        break;
                    case SourceTaskPdfLayout.Custom custom:
                        var ui = PlanPdfTaskUi(layoutResolver, taskId, dataTypeId, custom);
                        if (ui is PdfTaskUi.Unresolved unresolvedUi)
                        {
                            builder.Findings.Add(unresolvedUi.Finding);
                            blockedTasks.Add(taskId);
                        }
                        else
                        {
                            pdfTaskUis[taskId] = (custom, ui);
                        }
                        break;
                }
            }

            processRewriter.InsertPdfServiceTasks(
                [.. tasks.Where(t => !blockedTasks.Contains(t.TaskId))],
                pdfTaskUis.Keys.ToHashSet(StringComparer.Ordinal)
            );

            // Write each PDF service task's folder before the process: a folder no task uses yet is inert,
            // while a PDF service task without its folder would fail to render. A write interrupted here is
            // completed by a re-run (see UiFolderFiles).
            var written = new List<string>();
            foreach (var taskId in processRewriter.GetInsertedTasks())
            {
                if (pdfTaskUis.TryGetValue(taskId, out var pdfTaskUi) && FilesOf(pdfTaskUi.Ui) is { } files)
                {
                    builder.Edits.AddRange(files.PlanCopies(_files, pdfTaskUi.Source.PdfTaskUiFolder));
                    written.Add(taskId);
                }
            }

            // Only write when something changed; a run where every insertion was skipped or already
            // satisfied must not reformat the file for nothing.
            if (processRewriter.HasChanges && processRewriter.PlanEdit() is { } processEdit)
                builder.Edits.Add(processEdit);
            builder.Findings.AddRange(processRewriter.Findings);
            foreach (var taskId in processRewriter.GetInsertedTasks())
            {
                if (uncertain.TryGetValue(taskId, out var todo))
                    builder.Findings.Add(todo);
            }

            // Only now that their PDF service tasks render the PDFs are the data tasks' own PDF layouts unused.
            foreach (var taskId in written)
            {
                var (source, ui) = pdfTaskUis[taskId];
                var (removal, edits) = await SourcePdfLayoutRemoval.Plan(_files, source);
                builder.Edits.AddRange(edits);
                var sourceFolder = layoutResolver.EvidencePath(source.UiFolder);
                var destinationFolder = layoutResolver.EvidencePath(source.PdfTaskUiFolder);
                var name = source.PdfLayoutName;
                switch (ui)
                {
                    case PdfTaskUi.OwnLayoutSet layoutSet:
                        builder.Findings.Add(
                            UpgradeFinding.Warning(
                                "pdf.createdLayoutSet",
                                $"Task '{taskId}' renders its PDF from the custom layout '{name}' (pages.pdfLayoutName), "
                                    + "which a PDF service task in automatic mode (autoPdfTaskIds) would ignore. Gave PDF service task "
                                    + $"'{PdfProcessRewriter.PdfTaskIdFor(taskId)}' a layout set of its own in "
                                    + $"{destinationFolder.Value}, as Altinn Studio sets up a custom PDF: "
                                    + $"layouts/{name}.json, with its summaries pointing at task '{taskId}' (target.taskId), "
                                    + $"and no pages, so the app shows its own waiting view while the PDF is created. {SourceLayoutChange(sourceFolder.Value, name, removal)}",
                                [SettingsEvidence(sourceFolder)]
                            )
                        );
                        if (layoutSet.Retargeting is { ConvertedSummaries.Count: > 0 } converted)
                        {
                            var layoutPath = destinationFolder
                                .Combine(AppPaths.LayoutsFolderName)
                                .Combine($"{name}.json");
                            var message =
                                $"Converted the legacy Summary component(s) [{string.Join(", ", converted.ConvertedSummaries)}] in "
                                + $"{layoutPath.Value} to Summary2, since Summary is deprecated and cannot show another task's components. They "
                                + "summarize the same components, but may look different in the PDF, so review it.";
                            if (converted.ConvertedExcludedChildren)
                                message += " excludedChildren became overrides that hide those children.";
                            if (converted.DroppedProperties.Count > 0)
                                message +=
                                    $" Dropped {string.Join(", ", converted.DroppedProperties)}, which Summary2 has no counterpart for.";
                            builder.Findings.Add(
                                UpgradeFinding.Warning(
                                    "pdf.convertedSummaries",
                                    message,
                                    [new(layoutPath, 0, "Summary")]
                                )
                            );
                        }
                        break;
                    case PdfTaskUi.TaskFolderCopy copy:
                        builder.Findings.Add(
                            UpgradeFinding.Manual(
                                "pdf.reviewCopiedFolder",
                                $"Task '{taskId}' renders its PDF from the custom layout '{name}' (pages.pdfLayoutName), "
                                    + $"which refers to content only the task's own folder has: {FormatBlockers(copy.Blockers)}. So that the PDF "
                                    + $"keeps working, copied {sourceFolder.Value} to "
                                    + $"{destinationFolder.Value}, with an empty pages.order, which PDF service task "
                                    + $"'{PdfProcessRewriter.PdfTaskIdFor(taskId)}' renders the PDF from. {SourceLayoutChange(sourceFolder.Value, name, removal)} "
                                    + ReplaceCopy(taskId, name),
                                [SettingsEvidence(destinationFolder)]
                            )
                        );
                        break;
                }
            }

            // If any insertion was skipped, keep the legacy flag: stripping it now would leave the
            // app with neither the v8 flag nor the v9 service task (silently dropping PDF generation),
            // and the analyzer error is what tells the developer the migration needs manual work.
            // Successful insertions are kept; a re-run treats them as already migrated, so the flag
            // is stripped once the remaining task(s) have been handled manually.
            var skippedTasks = plan
                .Tasks.Select(t => t.TaskId)
                .Where(taskId => blockedTasks.Contains(taskId) || processRewriter.GetSkippedTasks().Contains(taskId))
                .ToList();
            if (skippedTasks.Count > 0)
            {
                builder.Findings.Add(
                    UpgradeFinding.Manual(
                        "pdf.insertTasks",
                        $"Could not insert the PDF service task(s) for [{string.Join(", ", skippedTasks)}] "
                            + "automatically, so these tasks generate no PDF in v9. Left applicationmetadata.json "
                            + "unchanged. Resolve the problems reported above (or add the service task(s) manually) "
                            + "and re-run the upgrade.",
                        [
                            .. skippedTasks.Select(id => UpgradeEvidence.File(AppPaths.Process, symbol: id)),
                            metadataFile.Evidence(symbol: "enablePdfCreation"),
                        ]
                    )
                );
                return builder.Build();
            }
        }

        // Strip the flag last, so a failure inserting service tasks above leaves metadata untouched.
        if (
            plan.Updated != metadata.Source
            && metadataDoc.ReplaceVerbatim(
                plan.Updated,
                candidate => PdfMetadataPlan.AcceptsRevision(metadata, MetadataEditor.ParseMetadata(candidate))
            )
                is { } updated
        )
        {
            builder.Edits.Add(updated);
        }

        return builder.Build();
    }

    // An unreadable process prevents inserting required tasks. A recheck alone has no such requirement.
    private PdfProcessRewriter? ReadProcess(MigrationResultBuilder? builder)
    {
        var processFile = _files.Read(_files.InApp(AppPaths.ProjectRelative(AppPaths.Process)));
        if (processFile is null)
        {
            builder?.Findings.Add(
                UpgradeFinding.Manual(
                    "pdf.missingProcess",
                    "applicationmetadata.json enables PDF creation, but config/process/process.bpmn was not "
                        + "found; cannot add PDF service task(s). Left applicationmetadata.json unchanged.",
                    [UpgradeEvidence.File(AppPaths.Process)]
                )
            );
            return null;
        }

        if (!processFile.TryAsText(out var processDoc))
        {
            builder?.Findings.Add(
                UpgradeFinding.Manual(
                    "pdf.invalidProcessEncoding",
                    "config/process/process.bpmn is not valid UTF-8 (it may use a legacy encoding such as "
                        + "ISO-8859-1); cannot add PDF service task(s). Left applicationmetadata.json unchanged. "
                        + "Convert the file to UTF-8 and re-run the upgrade.",
                    [UpgradeEvidence.File(AppPaths.Process)]
                )
            );
            return null;
        }

        try
        {
            return new PdfProcessRewriter(processDoc);
        }
        catch (XmlException ex)
        {
            builder?.Findings.Add(
                UpgradeFinding.Manual(
                    "pdf.invalidProcessXml",
                    $"config/process/process.bpmn is not valid XML ({ex.Message}); cannot add PDF service "
                        + "task(s). Left applicationmetadata.json unchanged. Fix the file and re-run the upgrade.",
                    [UpgradeEvidence.File(AppPaths.Process)]
                )
            );
            return null;
        }
    }

    private static void ReviewCopiedFolders(
        PdfProcessRewriter process,
        TaskUiSettings taskUi,
        MigrationResultBuilder builder
    )
    {
        if (taskUi.UiPath is not { } uiPath)
            return;

        foreach (var taskId in process.CustomPdfSources().Where(UpgradeApp.IsPlainFolderName))
        {
            if (!taskUi.CanUseTaskFolder(taskId))
                continue;

            var taskFolder = uiPath.Combine(taskId);
            var pdfFolder = uiPath.Combine(PdfProcessRewriter.PdfTaskIdFor(taskId));
            if (PdfTaskUiPlanner.ReviewCopy(taskUi.App, taskId, taskFolder, pdfFolder) is { } copy)
            {
                var sourceFolder = taskUi.DisplayPath(taskFolder);
                var destinationFolder = taskUi.EvidencePath(pdfFolder);
                builder.Findings.Add(
                    UpgradeFinding.Manual(
                        "pdf.reviewCopiedFolder",
                        $"The custom PDF layout '{copy.Layout}' in {destinationFolder.Value} still uses a copy "
                            + $"of {sourceFolder}: {FormatBlockers(copy.Blockers)}. "
                            + ReplaceCopy(taskId, copy.Layout),
                        [SettingsEvidence(destinationFolder)]
                    )
                );
            }
        }
    }

    /// <summary>
    /// The tasks to add a PDF service task after, each with the data model a gateway after it read in v8: the one the
    /// task's UI settings name, or else the first of its data types an instance may have. A task none of whose data
    /// types anything creates gets none, with a message saying so.
    /// </summary>
    private (
        List<(string TaskId, string? DataTypeId)> Tasks,
        Dictionary<string, UpgradeFinding> Uncertain,
        HashSet<string> BlockedTasks
    ) PlanPdfTasks(
        IReadOnlyList<TaskRequiringPdf> tasksRequiringPdf,
        DataElementCreators creators,
        TaskUiSettings taskUiSettings,
        MigrationResultBuilder builder
    )
    {
        var tasks = new List<(string TaskId, string? DataTypeId)>();
        var uncertain = new Dictionary<string, UpgradeFinding>(StringComparer.Ordinal);
        var blocked = new HashSet<string>(StringComparer.Ordinal);
        foreach (var task in tasksRequiringPdf)
        {
            // A data type without an id cannot be looked up, so it keeps its PDF.
            var creations = task
                .DataTypeIds.Select(id =>
                    (Id: id, Creation: id is null ? DataElementCreation.Created : creators.Of(id))
                )
                .ToList();
            var created = creations.Where(c => c.Creation == DataElementCreation.Created).ToList();
            var unknown = creations.Where(c => c.Creation == DataElementCreation.Unknown).ToList();
            if (created.Count == 0 && unknown.Count == 0)
            {
                if (_code.UnsupportedEncoding.Count > 0)
                {
                    var evidence = _code
                        .UnsupportedEncoding.Select(path => UpgradeEvidence.InApp(path, 0, ""))
                        .ToArray();
                    var files = string.Join(", ", evidence.Select(e => AppPaths.ProjectRelative(e.Path.Value)));
                    builder.Findings.Add(
                        UpgradeFinding.Manual(
                            "pdf.unreadableCSharpEncoding",
                            $"Could not check whether the app's code creates {ElementsOf(creations.Select(c => c.Id).OfType<string>())} for task '{task.TaskId}' because some C# files are not UTF-8 ({files}). Save them as UTF-8 and rerun the upgrade.",
                            evidence
                        )
                    );
                    blocked.Add(task.TaskId);
                    continue;
                }
                builder.Findings.Add(
                    UpgradeFinding.Info(
                        "pdf.noCreatedModels",
                        $"Skipped PDF service task insertion after task '{task.TaskId}': v8 made its PDF only when the instance had "
                            + $"{ElementsOf(creations.Select(c => c.Id).OfType<string>())}, and nothing in the app creates one.",
                        [UpgradeEvidence.File(AppPaths.Metadata, symbol: "dataTypes")]
                    )
                );
                continue;
            }

            if (created.Count == 0)
            {
                var sites = creators.UnknownCreations;
                var locations = string.Join(
                    ", ",
                    sites
                        .Select(c => c.Site.Line == 0 ? c.Site.RelativePath : $"{c.Site.RelativePath}:{c.Site.Line}")
                        .Distinct()
                );
                uncertain[task.TaskId] = UpgradeFinding.Manual(
                    "pdf.reviewCreation",
                    $"PDF service task '{PdfProcessRewriter.PdfTaskIdFor(task.TaskId)}' may be unwanted: v8 made the PDF of task "
                        + $"'{task.TaskId}' only when the instance had {ElementsOf(unknown.Select(c => c.Id).OfType<string>())}, and only the app's code may create one, "
                        + "where it creates data elements of a data type that is not a constant: "
                        + $"{locations}. If nothing creates one, remove "
                        + "the PDF service task from the process.",
                    [.. sites.Select(c => c.Site.Evidence(c.Symbol))]
                );
            }
            // SourceTaskPdfLayoutResolver reports an unreadable settings file and holds the task back.
            var gatewayDataType =
                taskUiSettings.FindDataTypeForTask(task.TaskId)
                ?? creations.First(c => c.Creation != DataElementCreation.None).Id;
            tasks.Add((task.TaskId, gatewayDataType));
        }

        return (tasks, uncertain, blocked);
    }

    /// <summary>
    /// Plans the UI folder of the PDF service task for <paramref name="taskId"/>, or says why it cannot be
    /// made (as <see cref="PdfTaskUi.Unresolved"/>).
    /// </summary>
    private PdfTaskUi PlanPdfTaskUi(
        SourceTaskPdfLayoutResolver layoutResolver,
        string taskId,
        string? dataTypeId,
        SourceTaskPdfLayout.Custom custom
    )
    {
        var ui = PdfTaskUiPlanner.Plan(_files, taskId, custom, dataTypeId);
        if (FilesOf(ui) is not { } files || files.CanWriteTo(_files, custom.PdfTaskUiFolder))
            return ui;

        var sourceFolder = layoutResolver.EvidencePath(custom.UiFolder);
        var destinationFolder = layoutResolver.DisplayPath(custom.PdfTaskUiFolder);
        return new PdfTaskUi.Unresolved(
            UpgradeFinding.Warning(
                "pdf.occupiedTaskFolder",
                $"Task '{taskId}' renders its PDF from the custom layout '{custom.PdfLayoutName}' (pages.pdfLayoutName), "
                    + "so its PDF service task needs a layout set of its own in "
                    + $"{destinationFolder}, but that folder already exists with other "
                    + "content. Skipped PDF service task insertion - move that folder aside and re-run the upgrade.",
                [SettingsEvidence(sourceFolder)]
            )
        );
    }

    private static UiFolderFiles? FilesOf(PdfTaskUi ui) =>
        ui switch
        {
            PdfTaskUi.OwnLayoutSet layoutSet => layoutSet.Files,
            PdfTaskUi.TaskFolderCopy copy => copy.Files,
            _ => null,
        };

    private static UpgradeEvidence SettingsEvidence(AppPath folder) =>
        new(folder.Combine(AppPaths.TaskSettingsFileName), 0, "pages.pdfLayoutName");

    private static string ElementsOf(IEnumerable<string> dataTypes) =>
        $"a {string.Join(" or ", dataTypes.Select(dataType => $"'{dataType}'"))} element";

    private static string FormatBlockers(IEnumerable<string> blockers) => string.Join("; ", blockers);

    private static string ReplaceCopy(string taskId, string layout) =>
        "Replace the copy with the layout set "
        + $"Altinn Studio uses for a custom PDF ({V9MigrationDocs.Pdf}): keep only layouts/{layout}.json "
        + "and an empty pages.order (keep pdfLayoutName and defaultDataType); point each Summary2 at task "
        + $"'{taskId}' with target.taskId, replace Summary components "
        + "with Summary2, and rework what is listed above.";

    private static string SourceLayoutChange(string sourceFolder, string name, PdfSourceChange change)
    {
        var what = $"pdfLayoutName and layouts/{name}.json";
        if (change.Disposition == PdfSourceDisposition.Removed)
            return $"Removed {what} from {sourceFolder}, which the PDF no longer uses.";

        var settings = $"{sourceFolder}/{AppPaths.TaskSettingsFileName}";
        var reason = change.Disposition switch
        {
            PdfSourceDisposition.RetainedLayoutSet =>
                "the task folder must still match its original layout set while the remaining bindings are resolved",
            PdfSourceDisposition.InvalidSettings => $"{settings} is not a JSON object",
            PdfSourceDisposition.ListedPage => $"'{name}' is one of the task's pages too",
            PdfSourceDisposition.Referenced => $"{change.Reference} refers to '{name}'",
            PdfSourceDisposition.UnsafeEdit =>
                $"pdfLayoutName cannot be removed from {settings} without changing the rest of it",
            _ => throw new ArgumentOutOfRangeException(nameof(change)),
        };
        return $"Kept {what} in {sourceFolder}, which the PDF no longer uses, since {reason}.";
    }
}
