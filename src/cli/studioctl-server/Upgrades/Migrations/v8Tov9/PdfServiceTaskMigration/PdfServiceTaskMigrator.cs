using System.Text;
using System.Xml;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.PdfServiceTaskMigration;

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
    private readonly AppFiles _files;
    private string ProjectFolder => _files.Root;
    private readonly CSharpSourceScanner _code;

    /// <param name="files">Current documents in the private working tree.</param>
    /// <param name="code">
    /// The app's C# source, on the pristine view (<see cref="CSharpSourceScanner.PristineView"/>), which the v8
    /// compilation binds before the other steps rewrite the code.
    /// </param>
    public PdfServiceTaskMigrator(AppFiles files, CSharpSourceScanner code)
    {
        _files = files;
        _code = code;
    }

    // When the target is unavailable, inspect the original pages without constructing task
    // folders, rewriting the process or suggesting that a service task was already installed.
    internal static async Task<IReadOnlyList<UpgradeFinding>> InspectSource(AppFiles files, CancellationToken token)
    {
        var revision = await files.ReadMetadata(token);
        if (revision?.Document is not { } metadata || PdfMetadataPlan.Create(metadata) is not { } plan)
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
            if (source is null || !PdfTaskUiPlanner.RequiresManualLayoutReview(task.TaskId, source))
                continue;

            var settings = Path.Join(source.UiFolder, AppPaths.TaskSettingsFileName);
            var location = new UpgradeEvidence(resolver.DisplayPath(settings), 0, task.TaskId)
            {
                Pdf = new PdfLayoutLocation(task.TaskId, source.PdfLayoutName),
            };
            findings.Add(
                UpgradeFinding.Decision(
                    "pdf.reviewLayout",
                    "pdf",
                    "reviewLayout",
                    UpgradeSeverity.Manual,
                    UpgradeDisposition.Blocked,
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

        var revision = await _files.ReadMetadata(token);
        if (revision is null)
        {
            // Nothing to migrate and no flag left behind, so no manual follow-up is implied.
            builder.Findings.Add(
                UpgradeFinding.Review("pdf.missingMetadata", evidence: [new(AppPaths.Metadata, 0, "")])
            );
            return builder.Build();
        }

        var metadata = revision.Document;
        if (revision.InvalidEncoding)
        {
            builder.Findings.Add(
                UpgradeFinding.Manual("pdf.invalidMetadataEncoding", evidence: [new(revision.Path.Value, 0, "")])
            );
            return builder.Build();
        }
        if (metadata is null)
        {
            builder.Findings.Add(
                UpgradeFinding.Manual("pdf.invalidMetadataJson", evidence: [new(revision.Path.Value, 0, "")])
            );
            return builder.Build();
        }

        var plan = PdfMetadataPlan.Create(metadata);
        if (plan is null)
        {
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Decision(
                        "metadata.pdfBinding",
                        "metadata",
                        "resolvePdfBinding",
                        UpgradeSeverity.Manual,
                        UpgradeDisposition.Manual,
                        [new UpgradeEvidence(revision.Path.Value, 0, "enablePdfCreation")]
                    ),
                ]
            );
        }

        foreach (var id in plan.UnboundModels)
        {
            builder.Findings.Add(
                UpgradeFinding.Review(
                    "pdf.unboundModel",
                    new UnboundPdfModel(id),
                    id ?? "",
                    [new(revision.Path.Value, 0, "enablePdfCreation")]
                )
            );
        }

        var taskUi = new TaskUiSettings(_files);
        var needsInsertion = plan.Tasks.Count > 0;
        var checkCopies =
            taskUi.UiFolder is { } folder
            && !File.Exists(Path.Combine(folder, AppPaths.LayoutSetsFileName))
            && Directory.EnumerateDirectories(folder, PdfProcessRewriter.PdfTaskPrefix + "*").Any();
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
            var (tasks, uncertain) = PlanPdfTasks(plan.Tasks, creators, taskUi, builder);

            // Decide how each task's PDF must render before changing anything. A task whose legacy PDF
            // came from a custom layout gets a layout set of its own for its PDF service task.
            var layoutResolver = new SourceTaskPdfLayoutResolver(taskUi);
            var pdfTaskUis = new Dictionary<string, (SourceTaskPdfLayout.Custom Source, PdfTaskUi Ui)>(
                StringComparer.Ordinal
            );
            var blockedTasks = new HashSet<string>(StringComparer.Ordinal);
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
                        if (!Directory.Exists(custom.PdfTaskUiFolder))
                        {
                            var folders = PdfLayoutFolders.From(custom, layoutResolver);
                            builder.Findings.Add(
                                UpgradeFinding.Manual(
                                    "pdf.existingTaskIgnoresLayout",
                                    folders,
                                    taskId,
                                    [folders.SourceSettings(taskId)]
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
            var written = new List<(string TaskId, IReadOnlyList<UiFileWrite> Files)>();
            foreach (var taskId in processRewriter.GetInsertedTasks())
            {
                if (pdfTaskUis.TryGetValue(taskId, out var pdfTaskUi) && FilesOf(pdfTaskUi.Ui) is { } files)
                {
                    var copies = files.PlanCopies(pdfTaskUi.Source.PdfTaskUiFolder);
                    builder.Edits.AddRange(copies.Select(copy => copy.Creation).OfType<DocumentEdit>());
                    written.Add((taskId, copies));
                }
            }

            // Only write when something changed; a run where every insertion was skipped or already
            // satisfied must not reformat the file for nothing.
            if (processRewriter.HasChanges)
                builder.Edits.Add(await processRewriter.PlanEdit());
            builder.Findings.AddRange(processRewriter.Findings);
            foreach (var taskId in processRewriter.GetInsertedTasks())
            {
                if (uncertain.TryGetValue(taskId, out var todo))
                    builder.Findings.Add(todo);
            }

            // Only now that their PDF service tasks render the PDFs are the data tasks' own PDF layouts unused.
            foreach (var (taskId, files) in written)
            {
                var (source, ui) = pdfTaskUis[taskId];
                var (removal, edits) = await SourcePdfLayoutRemoval.Plan(source, layoutResolver.DisplayPath);
                builder.Edits.AddRange(edits);
                var folders = PdfLayoutFolders.From(source, layoutResolver);
                var settings = folders.SourceSettings(taskId);
                var transfers = folders.Transfers(files, removal);
                switch (ui)
                {
                    case PdfTaskUi.OwnLayoutSet layoutSet:
                        builder.Findings.Add(
                            UpgradeFinding.Review(
                                "pdf.createdLayoutSet",
                                new PdfLayoutChange(folders, removal, transfers),
                                taskId,
                                [settings]
                            )
                        );
                        if (layoutSet.Retargeting is { ConvertedSummaries.Count: > 0 } converted)
                        {
                            var path = $"{folders.Destination}/{AppPaths.LayoutsFolderName}/{folders.Name}.json";
                            builder.Findings.Add(
                                UpgradeFinding.Review(
                                    "pdf.convertedSummaries",
                                    new PdfSummaries(
                                        converted.ConvertedSummaries,
                                        converted.ConvertedExcludedChildren,
                                        converted.DroppedProperties
                                    ),
                                    taskId,
                                    [new UpgradeEvidence(path, 0, "Summary") { Pdf = settings.Pdf }]
                                )
                            );
                        }
                        break;
                    case PdfTaskUi.TaskFolderCopy copy:
                        builder.Findings.Add(
                            new PdfFolderCopy(folders, copy.Blockers, removal, transfers).Review(taskId)
                        );
                        break;
                }
            }

            // If any insertion was skipped, keep the legacy flag: stripping it now would leave the
            // app with neither the v8 flag nor the v9 service task (silently dropping PDF generation),
            // and the analyzer error is what tells the developer the migration needs manual work.
            // Successful insertions are kept; a re-run treats them as already migrated, so the flag
            // is stripped once the remaining task(s) have been handled manually.
            var skippedTasks = tasks
                .Select(t => t.TaskId)
                .Where(taskId => blockedTasks.Contains(taskId) || processRewriter.GetSkippedTasks().Contains(taskId))
                .ToList();
            if (skippedTasks.Count > 0)
            {
                builder.Findings.Add(
                    UpgradeFinding.Manual(
                        "pdf.insertTasks",
                        new PendingPdfTasks([.. skippedTasks]),
                        evidence:
                        [
                            .. skippedTasks.Select(ProcessEvidence.Element),
                            new(revision.Path.Value, 0, "enablePdfCreation"),
                        ]
                    )
                );
                return builder.Build();
            }
        }

        // Strip the flag last, so a failure inserting service tasks above leaves metadata untouched.
        if (plan.Updated != metadata.Source)
        {
            var updated = revision.Replace(plan.Updated) with
            {
                AcceptsLaterRevision = candidate =>
                    PdfMetadataPlan.AcceptsRevision(metadata, MetadataRevision.Parse(candidate)),
            };
            builder.Edits.Add(updated);
        }

        return builder.Build();
    }

    // An unreadable process prevents inserting required tasks. A recheck alone has no such requirement.
    private PdfProcessRewriter? ReadProcess(MigrationResultBuilder? builder)
    {
        var processFile = AppFiles.Find(ProjectFolder, AppPaths.Process);
        if (processFile is null)
        {
            builder?.Findings.Add(UpgradeFinding.Manual("pdf.missingProcess", evidence: [ProcessEvidence.Document]));
            return null;
        }

        try
        {
            return new PdfProcessRewriter(processFile);
        }
        catch (DecoderFallbackException)
        {
            builder?.Findings.Add(
                UpgradeFinding.Manual("pdf.invalidProcessEncoding", evidence: [ProcessEvidence.Document])
            );
            return null;
        }
        catch (XmlException ex)
        {
            builder?.Findings.Add(
                UpgradeFinding.Manual(
                    "pdf.invalidProcessXml",
                    ProcessReadFailure.From(ex),
                    evidence: [ProcessEvidence.Document]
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
        if (taskUi.UiFolder is not { } folder)
            return;

        foreach (var taskId in process.CustomPdfSources().Where(TaskUiSettings.IsPlainFolderName))
        {
            var taskFolder = Path.Combine(folder, taskId);
            var pdfFolder = Path.Combine(folder, PdfProcessRewriter.PdfTaskIdFor(taskId));
            if (PdfTaskUiPlanner.ReviewCopy(taskId, taskFolder, pdfFolder) is { } copy)
            {
                var folders = new PdfLayoutFolders(
                    taskUi.DisplayPath(taskFolder),
                    taskUi.DisplayPath(pdfFolder),
                    copy.Layout
                );
                builder.Findings.Add(new PdfFolderCopy(folders, copy.Blockers).Review(taskId));
            }
        }
    }

    /// <summary>
    /// The tasks to add a PDF service task after, each with the data model a gateway after it read in v8: the one the
    /// task's UI settings name, or else the first of its data types an instance may have. A task none of whose data
    /// types anything creates gets none, with a message saying so.
    /// </summary>
    private static PdfTaskPlan PlanPdfTasks(
        IReadOnlyList<TaskRequiringPdf> tasksRequiringPdf,
        DataElementCreators creators,
        TaskUiSettings taskUiSettings,
        MigrationResultBuilder builder
    )
    {
        var tasks = new List<(string TaskId, string? DataTypeId)>();
        var uncertain = new Dictionary<string, UpgradeFinding>(StringComparer.Ordinal);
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
                builder.Findings.Add(
                    UpgradeFinding.Info(
                        "pdf.noCreatedModels",
                        new PdfModels([.. creations.Select(c => c.Id).OfType<string>()]),
                        task.TaskId,
                        [new(AppPaths.Metadata, 0, "dataTypes")]
                    )
                );
                continue;
            }

            if (created.Count == 0)
            {
                var sites = creators.UnknownCreations;
                uncertain[task.TaskId] = UpgradeFinding.ReviewChange(
                    "pdf.reviewCreation",
                    new PdfModels(
                        [.. unknown.Select(c => c.Id).OfType<string>()],
                        [.. sites.Select(c => c.Site).Distinct()]
                    ),
                    task.TaskId,
                    [.. sites.Select(c => c.Site.Evidence(c.Symbol))]
                );
            }
            // SourceTaskPdfLayoutResolver reports an unreadable settings file and holds the task back.
            var gatewayDataType =
                taskUiSettings.FindDataTypeForTask(task.TaskId)
                ?? creations.First(c => c.Creation != DataElementCreation.None).Id;
            tasks.Add((task.TaskId, gatewayDataType));
        }

        return new PdfTaskPlan(tasks, uncertain);
    }

    /// <summary>The tasks to add a PDF service task after, as <see cref="PlanPdfTasks"/> plans them.</summary>
    /// <param name="Tasks">Each task, with the data model to pin on the gateways after it.</param>
    /// <param name="Uncertain">
    /// The to-do for each task whose data types only the app's code may create, should its PDF service task be added.
    /// </param>
    private sealed record PdfTaskPlan(
        List<(string TaskId, string? DataTypeId)> Tasks,
        Dictionary<string, UpgradeFinding> Uncertain
    );

    /// <summary>
    /// Plans the UI folder of the PDF service task for <paramref name="taskId"/>, or says why it cannot be
    /// made (as <see cref="PdfTaskUi.Unresolved"/>).
    /// </summary>
    private static PdfTaskUi PlanPdfTaskUi(
        SourceTaskPdfLayoutResolver layoutResolver,
        string taskId,
        string? dataTypeId,
        SourceTaskPdfLayout.Custom custom
    )
    {
        var ui = PdfTaskUiPlanner.Plan(taskId, custom, dataTypeId, layoutResolver.DisplayPath);
        if (FilesOf(ui) is not { } files || files.CanWriteTo(custom.PdfTaskUiFolder))
            return ui;

        var folders = PdfLayoutFolders.From(custom, layoutResolver);
        return new PdfTaskUi.Unresolved(
            UpgradeFinding.Review("pdf.occupiedTaskFolder", folders, taskId, [folders.SourceSettings(taskId)])
        );
    }

    private static UiFolderFiles? FilesOf(PdfTaskUi ui) =>
        ui switch
        {
            PdfTaskUi.OwnLayoutSet layoutSet => layoutSet.Files,
            PdfTaskUi.TaskFolderCopy copy => copy.Files,
            _ => null,
        };
}
