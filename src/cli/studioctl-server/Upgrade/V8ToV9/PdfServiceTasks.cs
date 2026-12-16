using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Replaces the deprecated v8 <c>enablePdfCreation</c> flag with explicit <c>pdf</c> service tasks in
/// <c>process.bpmn</c>, gives tasks with a custom PDF layout (<c>pages.pdfLayoutName</c>) a layout set of their own
/// (or a copied task folder with a manual follow-up when the layout refers to other files of the task folder), removes
/// unused source PDF layouts, and strips <c>enablePdfCreation</c> from <c>applicationmetadata.json</c>.
/// </summary>
internal sealed class PdfServiceTasks : IMigration
{
    public string Id => "app.pdfServiceTasks";
    public string Name => "PDF service tasks";
    public string CleanMessage => "No task relies on enablePdfCreation";

    public void Define(MigrationBuilder migration)
    {
        var metadata = migration.Edits(FormsAppFiles.Metadata);
        var process = migration.Edits(FormsAppFiles.Process);
        var settings = migration.Edits(FormsAppFiles.UiFolderSettings);
        var layouts = migration.Edits(FormsAppFiles.Layouts);
        var uiFiles = migration.Edits(FormsAppFiles.UiFolderFiles);
        var layoutSets = migration.Reads(FormsAppFiles.LayoutSets);
        var code = migration.ReadsSource(V8Code.Files);

        migration.Runs(run =>
        {
            var metadataFile = run.Open(metadata);
            if (metadataFile is null)
            {
                run.Report(
                    Finding.Warning(
                        "pdf.missingMetadata",
                        $"Could not find {AppPaths.Metadata}; skipped PDF service task migration.",
                        [new Evidence(AppPath.Parse(AppPaths.Metadata))]
                    )
                );
                return;
            }

            var plan = PlanMetadata(metadataFile.Document);
            if (plan is null)
            {
                run.Report(
                    Finding.Manual(
                        "metadata.pdfBinding",
                        $"Check enablePdfCreation, appLogic and the task declarations in {metadataFile.Path}. The original PDF flags and process were kept.",
                        [new Evidence(metadataFile.Path, 0, "enablePdfCreation")]
                    )
                );
                return;
            }

            foreach (var unboundId in plan.UnboundModels)
            {
                run.Report(
                    Finding.Warning(
                        "pdf.unboundModel",
                        $"DataType '{unboundId}' has enablePdfCreation but no taskId; this was a no-op in "
                            + "the legacy backend, so no PDF service task was added.",
                        [new Evidence(metadataFile.Path, 0, "enablePdfCreation")]
                    )
                );
            }

            var settingsFiles = run.Open(settings);
            var layoutFiles = run.Open(layouts);
            var rawUiFiles = run.Open(uiFiles);
            var layoutSetsFile = run.Read(layoutSets);

            var uiIndex = new PdfUiIndex(settingsFiles, layoutFiles, rawUiFiles, layoutSetsFile);
            var needsInsertion = plan.Tasks.Count > 0;
            var checkCopies = uiIndex.HasAnyPdfTaskFolder;

            OpenFile<FormsProcessDocument>? processFile = null;
            if (needsInsertion || checkCopies)
                processFile = run.Open(process);

            var graph = processFile is null ? null : new V9ProcessGraph(processFile.Document);
            if (checkCopies && graph is not null)
                PdfUiPlanner.ReviewCopiedFolders(run, graph, uiIndex);

            if (needsInsertion)
            {
                if (processFile is null || graph is null)
                {
                    run.Report(
                        Finding.Manual(
                            "pdf.missingProcess",
                            $"{metadataFile.Path} enables PDF creation, but {AppPaths.Process} was not "
                                + $"found; cannot add PDF service task(s). Left {metadataFile.Path} unchanged.",
                            [new Evidence(AppPath.Parse(AppPaths.Process))]
                        )
                    );
                    return;
                }

                var codeFiles = run.Read(code);
                var creators = PdfDataElementCreators.Find(
                    metadataFile.Document,
                    graph,
                    layoutFiles,
                    uiIndex.FindDataTypeForLayoutSet,
                    codeFiles
                );

                var (tasks, uncertain, blockedTasks) = PlanPdfTasks(
                    run,
                    metadataFile.Path,
                    plan.Tasks,
                    creators,
                    uiIndex
                );

                var pdfTaskUis = PdfUiPlanner.PlanTasks(run, graph, tasks, uiIndex, blockedTasks);

                var rewrite = PdfProcessPlanner.InsertPdfServiceTasks(
                    processFile,
                    graph,
                    [.. tasks.Where(t => !blockedTasks.Contains(t.TaskId))],
                    pdfTaskUis.Keys.ToHashSet(StringComparer.Ordinal)
                );

                var writtenTasks = PdfUiPlanner.WritePlannedFolders(
                    run,
                    uiFiles,
                    rewrite.InsertedTasks,
                    pdfTaskUis,
                    uiIndex
                );

                foreach (var finding in rewrite.Findings)
                    run.Report(finding);

                foreach (var taskId in rewrite.InsertedTasks)
                {
                    if (uncertain.TryGetValue(taskId, out var manual))
                        run.Report(manual);
                }

                PdfUiPlanner.FinalizeWrittenTasks(run, writtenTasks, pdfTaskUis, uiIndex, codeFiles);

                var skippedTasks = plan
                    .Tasks.Select(t => t.TaskId)
                    .Where(taskId => blockedTasks.Contains(taskId) || rewrite.SkippedTasks.Contains(taskId))
                    .ToList();
                if (skippedTasks.Count > 0)
                {
                    run.Report(
                        Finding.Manual(
                            "pdf.insertTasks",
                            $"Could not insert the PDF service task(s) for [{string.Join(", ", skippedTasks)}] "
                                + $"automatically, so these tasks generate no PDF in v9. Left {metadataFile.Path} "
                                + "unchanged. Resolve the problems reported above (or add the service task(s) manually) "
                                + "and re-run the upgrade.",
                            [
                                .. skippedTasks.Select(id => new Evidence(processFile.Path, 0, id)),
                                new Evidence(metadataFile.Path, 0, "enablePdfCreation"),
                            ]
                        )
                    );
                    return;
                }
            }

            if (plan.HasAnyFlag)
                StripEnablePdfCreation(metadataFile);
        });
    }

    private sealed record TaskRequiringPdf(string TaskId, ValueList<string> DataTypeIds);

    private sealed record MetadataPlan(
        bool HasAnyFlag,
        ValueList<TaskRequiringPdf> Tasks,
        ValueList<string> UnboundModels
    );

    private static MetadataPlan? PlanMetadata(FormsApplicationMetadataDocument document)
    {
        var v8 = new V8ApplicationMetadataParser(document);
        var v9 = new V9ApplicationMetadataParser(document);

        if (!v8.TryParseEnablePdfCreation(out var rootFlag, out _))
            return null;

        var hasAnyFlag = rootFlag is not null;
        var anyDataTypeEnabled = false;
        var unbound = new List<string>();
        var assignments = new HashSet<(string Task, string Model)>();
        var models = new List<(string Task, string Model)>();

        foreach (var entry in document.DataTypes)
        {
            if (!v8.HasEnablePdfCreation(entry))
                continue;

            hasAnyFlag = true;
            if (!v8.TryParse(entry, out var before, out _) || !v9.TryParse(entry, out var after, out _))
                return null;

            if (
                string.IsNullOrWhiteSpace(before.Id)
                || !TaskBinding.TryCarry(before, after, out var carried)
                || (carried is { } list && list.Any(string.IsNullOrWhiteSpace))
            )
                return null;

            if (before.EnablePdfCreation == true)
                anyDataTypeEnabled = true;

            if (string.IsNullOrWhiteSpace(before.ClassRef))
                continue;

            var taskIds = carried ?? [];
            if (before.EnablePdfCreation == true && taskIds.Count == 0)
                unbound.Add(before.Id);

            foreach (var taskId in taskIds.Distinct(StringComparer.Ordinal))
            {
                if (!assignments.Add((taskId, before.Id)))
                    return null;
                if (before.EnablePdfCreation == true)
                    models.Add((taskId, before.Id));
            }
        }

        if (!hasAnyFlag)
            return new MetadataPlan(false, [], []);

        // Another data type's shadow fields can create a model, even if that type has no PDF flag.
        if (anyDataTypeEnabled)
        {
            foreach (var entry in document.DataTypes)
            {
                if (!v8.TryParseAppLogic(entry, out _, out _))
                    return null;
            }
        }

        var tasks = models
            .GroupBy(m => m.Task, m => m.Model, StringComparer.Ordinal)
            .Select(group => new TaskRequiringPdf(group.Key, [.. group]))
            .ToArray();

        return new MetadataPlan(true, [.. tasks], [.. unbound]);
    }

    private static void StripEnablePdfCreation(OpenFile<FormsApplicationMetadataDocument> metadataFile)
    {
        var writer = new V8ApplicationMetadataWriter(metadataFile.Edit);
        _ = writer.RemoveEnablePdfCreation();
        foreach (var entry in metadataFile.Document.DataTypes)
            _ = writer.RemoveEnablePdfCreation(entry);
    }

    private static (
        List<(string TaskId, string? DataTypeId)> Tasks,
        Dictionary<string, Finding> Uncertain,
        HashSet<string> BlockedTasks
    ) PlanPdfTasks(
        MigrationRun run,
        AppPath metadataPath,
        ValueList<TaskRequiringPdf> tasksRequiringPdf,
        PdfDataElementCreators creators,
        PdfUiIndex uiIndex
    )
    {
        var tasks = new List<(string TaskId, string? DataTypeId)>();
        var uncertain = new Dictionary<string, Finding>(StringComparer.Ordinal);
        var blocked = new HashSet<string>(StringComparer.Ordinal);

        foreach (var task in tasksRequiringPdf)
        {
            var creations = task.DataTypeIds.Select(id => (Id: id, Creation: creators.Of(id))).ToList();
            var created = creations.Where(c => c.Creation == DataElementCreation.Created).ToList();
            var unknown = creations.Where(c => c.Creation == DataElementCreation.Unknown).ToList();
            if (created.Count == 0 && unknown.Count == 0)
            {
                run.Report(
                    Finding.Info(
                        "pdf.noCreatedModels",
                        $"Skipped PDF service task insertion after task '{task.TaskId}': v8 made its PDF only when the instance had "
                            + $"{ElementsOf(creations.Select(c => c.Id))}, and nothing in the app creates one.",
                        [new Evidence(metadataPath, 0, "dataTypes")]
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
                        .Select(c => c.Line == 0 ? c.Path.Value : $"{c.Path.Value}:{c.Line}")
                        .Distinct(StringComparer.Ordinal)
                );
                uncertain[task.TaskId] = Finding.Manual(
                    "pdf.reviewCreation",
                    $"PDF service task '{PdfProcessPlanner.PdfTaskIdFor(task.TaskId)}' may be unwanted: v8 made the PDF of task "
                        + $"'{task.TaskId}' only when the instance had {ElementsOf(unknown.Select(c => c.Id))}, and only the app's code may create one, "
                        + "where it creates data elements of a data type that is not a constant: "
                        + $"{locations}. If nothing creates one, remove "
                        + "the PDF service task from the process.",
                    [.. sites.Select(c => new Evidence(c.Path, c.Line, c.Method))]
                );
            }

            var gatewayDataType =
                uiIndex.FindDataTypeForTask(task.TaskId)
                ?? creations.First(c => c.Creation != DataElementCreation.None).Id;
            tasks.Add((task.TaskId, gatewayDataType));
        }

        return (tasks, uncertain, blocked);
    }

    private static string ElementsOf(IEnumerable<string> dataTypes) =>
        $"a {string.Join(" or ", dataTypes.Select(dataType => $"'{dataType}'"))} element";
}
