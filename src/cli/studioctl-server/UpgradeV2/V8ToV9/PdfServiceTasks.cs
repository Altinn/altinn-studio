using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Replaces the deprecated v8 <c>enablePdfCreation</c> flag with explicit <c>pdf</c> service tasks in
/// <c>process.bpmn</c>, gives tasks with a custom PDF layout (<c>pages.pdfLayoutName</c>) a layout set of their own
/// (or a copied task folder with a manual follow-up when the layout refers to other files of the task folder), removes
/// unused source PDF layouts, and strips <c>enablePdfCreation</c> from <c>applicationmetadata.json</c>.
/// </summary>
internal sealed class PdfServiceTasks : IMigration
{
    private const string SettingsSchema = "https://altinncdn.no/schemas/json/layout/layoutSettings.schema.v1.json";
    private const string PdfGuide = "https://docs.altinn.studio/nb/altinn-studio/v8/guides/development/pdf";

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
        var code = migration.ReadsSource(FormsAppFiles.Code);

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

            var uiIndex = new UiIndex(settingsFiles, layoutFiles, rawUiFiles, layoutSetsFile);
            var needsInsertion = plan.Tasks.Count > 0;
            var checkCopies = uiIndex.HasAnyPdfTaskFolder;

            OpenFile<FormsProcessDocument>? processFile = null;
            if (needsInsertion || checkCopies)
                processFile = run.Open(process);

            if (checkCopies && processFile is not null)
                ReviewCopiedFolders(run, processFile.Document, uiIndex);

            if (needsInsertion)
            {
                if (processFile is null)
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
                    processFile.Document,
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

                var pdfTaskUis = new Dictionary<string, (CustomSource Source, PlannedUi Ui)>(StringComparer.Ordinal);
                foreach (var (taskId, dataTypeId) in tasks)
                {
                    run.Token.ThrowIfCancellationRequested();
                    switch (ResolveSourcePdfLayout(taskId, uiIndex))
                    {
                        case SourceLayout.Unresolved unresolved:
                            run.Report(unresolved.Finding);
                            blockedTasks.Add(taskId);
                            break;
                        case SourceLayout.Custom custom
                            when PdfProcessPlanner.HasPdfServiceTaskFor(processFile.Document, taskId):
                            if (!uiIndex.FolderExists(custom.PdfTaskFolderName))
                            {
                                var sourceFolder = $"{AppPaths.Ui}/{custom.FolderName}";
                                var destinationFolder = $"{AppPaths.Ui}/{custom.PdfTaskFolderName}";
                                var pdfTaskId = PdfProcessPlanner.PdfTaskIdFor(taskId);
                                run.Report(
                                    Finding.Manual(
                                        "pdf.existingTaskIgnoresLayout",
                                        $"PDF service task '{pdfTaskId}' already exists without a layout set of its own, so it does not "
                                            + $"render the custom layout '{custom.PdfLayoutName}' (pages.pdfLayoutName in "
                                            + $"{sourceFolder}) that task '{taskId}' rendered its PDF from before the "
                                            + $"upgrade. To keep that PDF, give it the layout set Altinn Studio uses for a custom PDF "
                                            + $"({PdfGuide}): {destinationFolder} with "
                                            + $"layouts/{custom.PdfLayoutName}.json, whose Summary2 components point at task '{taskId}' with "
                                            + "target.taskId (replace Summary components with Summary2), and a Settings.json with pdfLayoutName "
                                            + $"'{custom.PdfLayoutName}', an empty pages.order and defaultDataType. Then remove autoPdfTaskIds from "
                                            + $"'{pdfTaskId}'.",
                                        [SettingsEvidence(custom.SettingsFile.Path)]
                                    )
                                );
                            }

                            break;
                        case SourceLayout.Custom custom:
                            var plannedUi = PlanPdfTaskUi(taskId, dataTypeId, custom, uiIndex);
                            if (plannedUi is PlannedUi.Unresolved unresolvedUi)
                            {
                                run.Report(unresolvedUi.Finding);
                                blockedTasks.Add(taskId);
                            }
                            else
                            {
                                pdfTaskUis[taskId] = (custom.Source, plannedUi);
                            }

                            break;
                    }
                }

                var rewrite = PdfProcessPlanner.InsertPdfServiceTasks(
                    processFile,
                    [.. tasks.Where(t => !blockedTasks.Contains(t.TaskId))],
                    pdfTaskUis.Keys.ToHashSet(StringComparer.Ordinal)
                );

                var writtenTasks = new List<string>();
                foreach (var taskId in rewrite.InsertedTasks)
                {
                    if (pdfTaskUis.TryGetValue(taskId, out var planned) && planned.Ui.Files is { } plannedFiles)
                    {
                        WritePlannedFolder(run, uiFiles, planned.Source.PdfTaskFolderName, plannedFiles, uiIndex);
                        writtenTasks.Add(taskId);
                    }
                }

                foreach (var finding in rewrite.Findings)
                    run.Report(finding);

                foreach (var taskId in rewrite.InsertedTasks)
                {
                    if (uncertain.TryGetValue(taskId, out var manual))
                        run.Report(manual);
                }

                foreach (var taskId in writtenTasks)
                {
                    var (source, ui) = pdfTaskUis[taskId];
                    var removal = RemoveSourcePdfLayout(run, source, uiIndex, codeFiles);
                    var sourceFolder = $"{AppPaths.Ui}/{source.FolderName}";
                    var destinationFolder = $"{AppPaths.Ui}/{source.PdfTaskFolderName}";
                    var name = source.PdfLayoutName;
                    switch (ui)
                    {
                        case PlannedUi.OwnLayoutSet layoutSet:
                            run.Report(
                                Finding.Warning(
                                    "pdf.createdLayoutSet",
                                    $"Task '{taskId}' renders its PDF from the custom layout '{name}' (pages.pdfLayoutName), "
                                        + "which a PDF service task in automatic mode (autoPdfTaskIds) would ignore. Gave PDF service task "
                                        + $"'{PdfProcessPlanner.PdfTaskIdFor(taskId)}' a layout set of its own in "
                                        + $"{destinationFolder}, as Altinn Studio sets up a custom PDF: "
                                        + $"layouts/{name}.json, with its summaries pointing at task '{taskId}' (target.taskId), "
                                        + $"and no pages, so the app shows its own waiting view while the PDF is created. {SourceLayoutChange(sourceFolder, name, removal)}",
                                    [SettingsEvidence(source.SettingsFile.Path)]
                                )
                            );
                            if (layoutSet.Retargeting is { ConvertedSummaries.Count: > 0 } converted)
                            {
                                var layoutPath = AppPath.Parse(
                                    $"{destinationFolder}/{AppPaths.LayoutsFolderName}/{name}.json"
                                );
                                var message =
                                    $"Converted the legacy Summary component(s) [{string.Join(", ", converted.ConvertedSummaries)}] in "
                                    + $"{layoutPath} to Summary2, since Summary is deprecated and cannot show another task's components. They "
                                    + "summarize the same components, but may look different in the PDF, so review it.";
                                if (converted.ConvertedExcludedChildren)
                                    message += " excludedChildren became overrides that hide those children.";
                                if (converted.DroppedProperties.Count > 0)
                                    message +=
                                        $" Dropped {string.Join(", ", converted.DroppedProperties)}, which Summary2 has no counterpart for.";
                                run.Report(
                                    Finding.Warning(
                                        "pdf.convertedSummaries",
                                        message,
                                        [new Evidence(layoutPath, 0, "Summary")]
                                    )
                                );
                            }

                            break;
                        case PlannedUi.TaskFolderCopy copy:
                            var destSettings = AppPath.Parse($"{destinationFolder}/{AppPaths.TaskSettingsFileName}");
                            run.Report(
                                Finding.Manual(
                                    "pdf.reviewCopiedFolder",
                                    $"Task '{taskId}' renders its PDF from the custom layout '{name}' (pages.pdfLayoutName), "
                                        + $"which refers to content only the task's own folder has: {FormatBlockers(copy.Blockers)}. So that the PDF "
                                        + $"keeps working, copied {sourceFolder} to "
                                        + $"{destinationFolder}, with an empty pages.order, which PDF service task "
                                        + $"'{PdfProcessPlanner.PdfTaskIdFor(taskId)}' renders the PDF from. {SourceLayoutChange(sourceFolder, name, removal)} "
                                        + ReplaceCopy(taskId, name),
                                    [SettingsEvidence(destSettings)]
                                )
                            );
                            break;
                    }
                }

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
        UiIndex uiIndex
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

    private sealed record CustomSource(
        string FolderName,
        string PdfTaskFolderName,
        string PdfLayoutName,
        string? DefaultDataType,
        string? Schema,
        V9UiPages Pages,
        OpenFile<FormsUiSettingsDocument> SettingsFile,
        bool RetainForLayoutMigration = false
    );

    private abstract record SourceLayout
    {
        public sealed record Automatic : SourceLayout;

        public sealed record Custom(CustomSource Source) : SourceLayout
        {
            public string FolderName => Source.FolderName;
            public string PdfTaskFolderName => Source.PdfTaskFolderName;
            public string PdfLayoutName => Source.PdfLayoutName;
            public OpenFile<FormsUiSettingsDocument> SettingsFile => Source.SettingsFile;
        }

        public sealed record Unresolved(Finding Finding) : SourceLayout;
    }

    private static SourceLayout ResolveSourcePdfLayout(string taskId, UiIndex uiIndex)
    {
        if (!IsPlainFolderName(taskId))
            return new SourceLayout.Automatic();

        if (uiIndex.LayoutSetsFile is { } layoutSetsFile)
            return ResolveFromLayoutSets(layoutSetsFile, taskId, uiIndex);

        return ResolveFromFolder(taskId, taskId, uiIndex);
    }

    private static SourceLayout ResolveFromLayoutSets(
        ReadFile<FormsLayoutSetsDocument> layoutSetsFile,
        string taskId,
        UiIndex uiIndex
    )
    {
        var set = uiIndex.FirstLayoutSetForTask(taskId);
        if (set is null || !IsPlainFolderName(set.Id))
            return new SourceLayout.Automatic();

        var layout = ResolveFromFolder(set.Id, taskId, uiIndex);
        if (layout is not SourceLayout.Custom custom)
            return layout;

        return new SourceLayout.Unresolved(
            Finding.Warning(
                "pdf.pendingLayoutSet",
                $"Task '{taskId}' renders its PDF from the custom layout '{custom.PdfLayoutName}' (pages.pdfLayoutName "
                    + $"in layout set '{set.Id}'), and its PDF service task needs a layout set of its own, made "
                    + "from the task's folder. Layout sets have not been moved to task folders yet, so skipped PDF "
                    + "service task insertion - finish the layout-set migration and re-run the upgrade.",
                [new Evidence(layoutSetsFile.Path, 0, set.Id)]
            )
        );
    }

    private static SourceLayout ResolveFromFolder(string folderName, string taskId, UiIndex uiIndex)
    {
        if (!uiIndex.SettingsByFolder.TryGetValue(folderName, out var settingsFile))
            return new SourceLayout.Automatic();

        var parser = new V9UiSettingsParser(settingsFile.Document);
        if (!parser.TryParse(out var settings, out _))
        {
            return new SourceLayout.Unresolved(
                Finding.Warning(
                    "pdf.ambiguousSettings",
                    $"{settingsFile.Path} must contain one settings object without duplicate or ambiguous "
                        + $"declarations. Skipped PDF service task insertion for '{taskId}' until the file is fixed.",
                    [SettingsEvidence(settingsFile.Path)]
                )
            );
        }

        if (!parser.TryParsePages(out var pages, out var pagesProblem))
        {
            if (pagesProblem.Path.EndsWith("/pdfLayoutName", StringComparison.Ordinal))
            {
                return new SourceLayout.Unresolved(
                    Finding.Warning(
                        "pdf.invalidLayoutName",
                        $"pages.pdfLayoutName in {settingsFile.Path} is not a string, so it is unknown which "
                            + $"layout task '{taskId}' renders its PDF from. Skipped PDF service task insertion - set it "
                            + "to the name of the PDF layout (or remove it) and re-run the upgrade.",
                        [SettingsEvidence(settingsFile.Path)]
                    )
                );
            }

            return new SourceLayout.Unresolved(
                Finding.Warning(
                    "pdf.ambiguousSettings",
                    $"{settingsFile.Path} must contain one settings object without duplicate or ambiguous "
                        + $"declarations. Skipped PDF service task insertion for '{taskId}' until the file is fixed.",
                    [SettingsEvidence(settingsFile.Path)]
                )
            );
        }

        if (pages is null || pages.PdfLayoutName is not { Length: > 0 } pdfLayoutName)
            return new SourceLayout.Automatic();

        return new SourceLayout.Custom(
            new CustomSource(
                folderName,
                PdfProcessPlanner.PdfTaskIdFor(taskId),
                pdfLayoutName,
                settings.DefaultDataType,
                settings.Schema,
                pages,
                settingsFile
            )
        );
    }

    private abstract record PlannedUi
    {
        public virtual Dictionary<string, byte[]>? Files => null;

        public sealed record OwnLayoutSet(
            Dictionary<string, byte[]> PlannedFiles,
            PdfLayoutRetargetingResult Retargeting
        ) : PlannedUi
        {
            public override Dictionary<string, byte[]> Files => PlannedFiles;
        }

        public sealed record TaskFolderCopy(Dictionary<string, byte[]> PlannedFiles, ValueList<string> Blockers)
            : PlannedUi
        {
            public override Dictionary<string, byte[]> Files => PlannedFiles;
        }

        public sealed record Unresolved(Finding Finding) : PlannedUi;
    }

    private static PlannedUi PlanPdfTaskUi(
        string taskId,
        string? taskDataType,
        SourceLayout.Custom custom,
        UiIndex uiIndex
    )
    {
        var source = custom.Source;
        var layoutsFolder = $"{AppPaths.Ui}/{source.FolderName}/{AppPaths.LayoutsFolderName}";
        if (
            !IsPlainFolderName(source.PdfLayoutName)
            || !uiIndex.TryGetLayout(source.FolderName, source.PdfLayoutName, out var layoutFile)
        )
        {
            return new PlannedUi.Unresolved(
                Finding.Warning(
                    "pdf.missingLayout",
                    $"pages.pdfLayoutName in {source.SettingsFile.Path} names the layout '{source.PdfLayoutName}', "
                        + $"which {layoutsFolder} does not have, so "
                        + $"task '{taskId}' has no PDF layout to migrate. Skipped PDF service task insertion - set "
                        + "pdfLayoutName to the name of the PDF layout (or remove it) and re-run the upgrade.",
                    [SettingsEvidence(source.SettingsFile.Path)]
                )
            );
        }

        var retargetEdit = layoutFile.Document.Edit();
        var retargeting = PdfLayoutRetargeter.Retarget(layoutFile.Document, retargetEdit, source.PdfLayoutName, taskId);
        var dataType = source.DefaultDataType ?? taskDataType;
        var blockers = retargeting.Blockers;
        if (dataType is null)
            blockers = [.. blockers, "no data model is known for the task (its settings have no defaultDataType)"];

        PlannedUi planned;
        if (blockers.Count > 0 || dataType is null)
        {
            var files = BuildTaskFolderCopy(source, uiIndex);
            planned = new PlannedUi.TaskFolderCopy(files, blockers);
        }
        else
        {
            var settingsContent = BuildPdfTaskSettings(source, dataType);
            var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                [AppPaths.TaskSettingsFileName] = settingsContent.Encode(),
                [$"{AppPaths.LayoutsFolderName}/{source.PdfLayoutName}.json"] = retargetEdit.ToContent().Encode(),
            };
            planned = new PlannedUi.OwnLayoutSet(files, retargeting);
        }

        if (planned.Files is { } plannedFiles && !uiIndex.CanWriteFolder(source.PdfTaskFolderName, plannedFiles))
        {
            var destinationFolder = $"{AppPaths.Ui}/{source.PdfTaskFolderName}";
            return new PlannedUi.Unresolved(
                Finding.Warning(
                    "pdf.occupiedTaskFolder",
                    $"Task '{taskId}' renders its PDF from the custom layout '{source.PdfLayoutName}' (pages.pdfLayoutName), "
                        + "so its PDF service task needs a layout set of its own in "
                        + $"{destinationFolder}, but that folder already exists with other "
                        + "content. Skipped PDF service task insertion - move that folder aside and re-run the upgrade.",
                    [SettingsEvidence(source.SettingsFile.Path)]
                )
            );
        }

        return planned;
    }

    private static TextContent BuildPdfTaskSettings(CustomSource source, string dataType)
    {
        var template = EmptySettingsLike(source.SettingsFile.Document.Content);
        if (!FormsUiSettingsDocument.TryParse(template, out var doc, out _))
            throw new InvalidOperationException("Failed to create an empty UI settings document.");

        var edit = doc.Edit();
        var writer = new V9UiSettingsWriter(edit);
        writer.SetSchema(source.Schema ?? SettingsSchema);
        writer.SetPdfPages(source.PdfLayoutName, [], source.Pages.HideAppNameInPdf);
        writer.SetDefaultDataType(dataType);
        return edit.ToContent();
    }

    private static Dictionary<string, byte[]> BuildTaskFolderCopy(CustomSource source, UiIndex uiIndex)
    {
        var copy = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (relativePath, bytes) in uiIndex.FilesInFolder(source.FolderName))
            copy[relativePath] = bytes;

        var edit = source.SettingsFile.Document.Edit();
        var writer = new V9UiSettingsWriter(edit);
        _ = writer.RemovePageGroups();
        writer.SetPageOrder([]);
        copy[AppPaths.TaskSettingsFileName] = edit.ToContent().Encode();
        return copy;
    }

    private static TextContent EmptySettingsLike(TextContent source)
    {
        var newline = source.Value.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var trailing = source.Value.EndsWith('\n') ? newline : string.Empty;
        return TextContent.From($"{{{newline}}}{trailing}", source.HasBom);
    }

    private static void WritePlannedFolder(
        MigrationRun run,
        RawEdit uiFiles,
        string pdfTaskFolderName,
        Dictionary<string, byte[]> plannedFiles,
        UiIndex uiIndex
    )
    {
        foreach (var (relativePath, bytes) in plannedFiles.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var path = AppPath.Parse($"{AppPaths.Ui}/{pdfTaskFolderName}/{relativePath}");
            if (uiIndex.FileExists(path))
                continue;
            _ = run.Create(uiFiles, path, bytes);
        }
    }

    private static void ReviewCopiedFolders(MigrationRun run, FormsProcessDocument process, UiIndex uiIndex)
    {
        if (uiIndex.LayoutSetsFile is not null)
            return;

        foreach (var taskId in PdfProcessPlanner.CustomPdfSources(process))
        {
            if (!IsPlainFolderName(taskId))
                continue;

            var pdfFolder = PdfProcessPlanner.PdfTaskIdFor(taskId);
            if (!uiIndex.SettingsByFolder.TryGetValue(pdfFolder, out var pdfSettingsFile))
                continue;

            var parser = new V9UiSettingsParser(pdfSettingsFile.Document);
            if (
                !parser.TryParsePages(out var pages, out _)
                || pages is null
                || !pages.HasOrder
                || pages.Order.Count != 0
                || pages.Groups is not null
                || pages.PdfLayoutName is not { Length: > 0 } layoutName
                || !IsPlainFolderName(layoutName)
                || !uiIndex.TryGetLayout(pdfFolder, layoutName, out var pdfLayoutFile)
                || !uiIndex.HasCopiedPage(taskId, pdfFolder, layoutName)
            )
            {
                continue;
            }

            var retargeting = PdfLayoutRetargeter.Retarget(pdfLayoutFile.Document, edit: null, layoutName, taskId);
            ValueList<string> blockers;
            if (retargeting.Blockers.Count > 0)
            {
                blockers = retargeting.Blockers;
            }
            else if (!parser.TryParse(out var settings, out _))
            {
                blockers = ["the PDF settings contain ambiguous declarations"];
            }
            else if (settings.DefaultDataType is null)
            {
                blockers = ["the PDF settings have no defaultDataType"];
            }
            else if (retargeting.WouldChange)
            {
                blockers = ["its summaries still need to be converted or pointed at the source task"];
            }
            else
            {
                continue;
            }

            var sourceFolder = $"{AppPaths.Ui}/{taskId}";
            var destinationFolder = $"{AppPaths.Ui}/{pdfFolder}";
            run.Report(
                Finding.Manual(
                    "pdf.reviewCopiedFolder",
                    $"The custom PDF layout '{layoutName}' in {destinationFolder} still uses a copy "
                        + $"of {sourceFolder}: {FormatBlockers(blockers)}. "
                        + ReplaceCopy(taskId, layoutName),
                    [SettingsEvidence(pdfSettingsFile.Path)]
                )
            );
        }
    }

    private enum SourceDisposition
    {
        Removed,
        ListedPage,
        RetainedLayoutSet,
        Referenced,
    }

    private readonly record struct SourceChange(SourceDisposition Disposition, string? Reference = null);

    private static SourceChange RemoveSourcePdfLayout(
        MigrationRun run,
        CustomSource source,
        UiIndex uiIndex,
        ValueList<CSharpSource> codeFiles
    )
    {
        if (source.RetainForLayoutMigration)
            return new SourceChange(SourceDisposition.RetainedLayoutSet);

        var name = source.PdfLayoutName;
        if (IsInPageOrder(source.Pages, name))
            return new SourceChange(SourceDisposition.ListedPage);

        if (uiIndex.FindReference(source.FolderName, source.PdfTaskFolderName, name, codeFiles) is { } referrer)
            return new SourceChange(SourceDisposition.Referenced, referrer.Value);

        _ = new V9UiSettingsWriter(source.SettingsFile.Edit).RemovePdfLayoutName();
        if (uiIndex.TryGetLayout(source.FolderName, name, out var layoutFile))
            run.Delete(layoutFile);

        return new SourceChange(SourceDisposition.Removed);
    }

    private static bool IsInPageOrder(V9UiPages pages, string page)
    {
        if (pages.Order.Contains(page))
            return true;

        if (pages.Groups is not { } groups)
            return false;

        foreach (var group in groups)
        {
            if (group.Contains(page))
                return true;
        }

        return false;
    }

    private static bool IsPlainFolderName(string name) =>
        name.Length > 0 && name is not ("." or "..") && name.IndexOfAny(['/', '\\']) < 0;

    private static Evidence SettingsEvidence(AppPath path) => new(path, 0, "pages.pdfLayoutName");

    private static string ElementsOf(IEnumerable<string> dataTypes) =>
        $"a {string.Join(" or ", dataTypes.Select(dataType => $"'{dataType}'"))} element";

    private static string FormatBlockers(IEnumerable<string> blockers) => string.Join("; ", blockers);

    private static string ReplaceCopy(string taskId, string layout) =>
        "Replace the copy with the layout set "
        + $"Altinn Studio uses for a custom PDF ({PdfGuide}): keep only layouts/{layout}.json "
        + "and an empty pages.order (keep pdfLayoutName and defaultDataType); point each Summary2 at task "
        + $"'{taskId}' with target.taskId, replace Summary components "
        + "with Summary2, and rework what is listed above.";

    private static string SourceLayoutChange(string sourceFolder, string name, SourceChange change)
    {
        var what = $"pdfLayoutName and layouts/{name}.json";
        if (change.Disposition == SourceDisposition.Removed)
            return $"Removed {what} from {sourceFolder}, which the PDF no longer uses.";

        var reason = change.Disposition switch
        {
            SourceDisposition.RetainedLayoutSet =>
                "the task folder must still match its original layout set while the remaining bindings are resolved",
            SourceDisposition.ListedPage => $"'{name}' is one of the task's pages too",
            SourceDisposition.Referenced => $"{change.Reference} refers to '{name}'",
            _ => throw new ArgumentOutOfRangeException(nameof(change)),
        };
        return $"Kept {what} in {sourceFolder}, which the PDF no longer uses, since {reason}.";
    }

    private sealed class UiIndex
    {
        private readonly Dictionary<string, OpenFile<FormsLayoutDocument>> _layoutsByPath;
        private readonly Dictionary<string, List<(string RelativePath, RawFile File)>> _rawByFolder;
        private readonly HashSet<AppPath> _allRawPaths;
        private readonly ValueList<V8LayoutSet> _parsedSets;

        public UiIndex(
            ValueList<OpenFile<FormsUiSettingsDocument>> settings,
            ValueList<OpenFile<FormsLayoutDocument>> layouts,
            ValueList<RawFile> rawFiles,
            ReadFile<FormsLayoutSetsDocument>? layoutSetsFile
        )
        {
            LayoutSetsFile = layoutSetsFile;
            SettingsByFolder = settings.ToDictionary(file => FolderOf(file.Path), StringComparer.Ordinal);
            _layoutsByPath = layouts.ToDictionary(file => file.Path.Value, StringComparer.Ordinal);
            _allRawPaths = rawFiles.Select(f => f.Path).ToHashSet();

            _rawByFolder = new Dictionary<string, List<(string RelativePath, RawFile File)>>(StringComparer.Ordinal);
            foreach (var file in rawFiles)
            {
                var (folder, relative) = SplitFolderAndRelative(file.Path);
                if (!_rawByFolder.TryGetValue(folder, out var list))
                {
                    list = [];
                    _rawByFolder.Add(folder, list);
                }

                list.Add((relative, file));
            }

            if (layoutSetsFile is not null)
            {
                var parser = new V8LayoutSetsParser(layoutSetsFile.Document);
                var sets = new List<V8LayoutSet>();
                foreach (var entry in layoutSetsFile.Document.Sets)
                {
                    if (parser.TryParse(entry, out var set, out _))
                        sets.Add(set);
                }

                _parsedSets = [.. sets];
            }
        }

        public ReadFile<FormsLayoutSetsDocument>? LayoutSetsFile { get; }

        public Dictionary<string, OpenFile<FormsUiSettingsDocument>> SettingsByFolder { get; }

        public bool HasAnyPdfTaskFolder =>
            _rawByFolder.Keys.Any(folder =>
                folder.StartsWith(PdfProcessPlanner.PdfTaskPrefix, StringComparison.Ordinal)
            )
            || SettingsByFolder.Keys.Any(folder =>
                folder.StartsWith(PdfProcessPlanner.PdfTaskPrefix, StringComparison.Ordinal)
            );

        public bool FolderExists(string folderName) =>
            _rawByFolder.ContainsKey(folderName) || SettingsByFolder.ContainsKey(folderName);

        public bool FileExists(AppPath path) => _allRawPaths.Contains(path);

        public V8LayoutSet? FirstLayoutSetForTask(string taskId) =>
            _parsedSets.FirstOrDefault(set => set.Tasks.Contains(taskId));

        public string? FindDataTypeForTask(string taskId) => FindDataType(taskId, isTask: true);

        public string? FindDataTypeForLayoutSet(string layoutSetId) => FindDataType(layoutSetId, isTask: false);

        public bool TryGetLayout(
            string folderName,
            string layoutName,
            [NotNullWhen(true)] out OpenFile<FormsLayoutDocument>? file
        )
        {
            var key = $"{AppPaths.Ui}/{folderName}/{AppPaths.LayoutsFolderName}/{layoutName}.json";
            return _layoutsByPath.TryGetValue(key, out file);
        }

        public IEnumerable<(string RelativePath, byte[] Bytes)> FilesInFolder(string folderName) =>
            _rawByFolder.TryGetValue(folderName, out var list)
                ? list.Select(item => (item.RelativePath, item.File.Bytes.ToArray()))
                : [];

        public bool CanWriteFolder(string folderName, Dictionary<string, byte[]> plannedFiles)
        {
            if (!_rawByFolder.TryGetValue(folderName, out var existing))
                return true;

            foreach (var (relativePath, rawFile) in existing)
            {
                if (
                    !plannedFiles.TryGetValue(relativePath, out var planned)
                    || !rawFile.Bytes.Span.SequenceEqual(planned)
                )
                {
                    return false;
                }
            }

            return true;
        }

        public bool HasCopiedPage(string taskFolder, string pdfFolder, string pdfLayoutName)
        {
            if (!_rawByFolder.TryGetValue(pdfFolder, out var pdfFiles))
                return false;
            if (!_rawByFolder.TryGetValue(taskFolder, out var taskFiles))
                return false;

            var taskByRelative = taskFiles.ToDictionary(
                item => item.RelativePath,
                item => item.File,
                StringComparer.Ordinal
            );
            var pdfLayoutRelative = $"{AppPaths.LayoutsFolderName}/{pdfLayoutName}.json";
            var layoutsPrefix = $"{AppPaths.LayoutsFolderName}/";
            foreach (var (relative, file) in pdfFiles)
            {
                if (
                    relative == pdfLayoutRelative
                    || !relative.StartsWith(layoutsPrefix, StringComparison.Ordinal)
                    || !relative.EndsWith(".json", StringComparison.Ordinal)
                    || relative.IndexOf('/', layoutsPrefix.Length) >= 0
                )
                {
                    continue;
                }

                if (
                    taskByRelative.TryGetValue(relative, out var original)
                    && file.Bytes.Span.SequenceEqual(original.Bytes.Span)
                )
                {
                    return true;
                }
            }

            return false;
        }

        public AppPath? FindReference(
            string sourceFolder,
            string pdfTaskFolder,
            string pdfLayoutName,
            ValueList<CSharpSource> codeFiles
        )
        {
            var literal = $"\"{pdfLayoutName}\"";
            var sourceLayoutPath = $"{AppPaths.Ui}/{sourceFolder}/{AppPaths.LayoutsFolderName}/{pdfLayoutName}.json";
            var pdfFolderPrefix = $"{AppPaths.Ui}/{pdfTaskFolder}/";

            if (
                LayoutSetsFile is { } mapping
                && mapping.Document.Content.Value.Contains(literal, StringComparison.Ordinal)
            )
            {
                return mapping.Path;
            }

            foreach (var list in _rawByFolder.Values)
            {
                foreach (var (_, file) in list)
                {
                    var path = file.Path.Value;
                    if (
                        !path.EndsWith(".json", StringComparison.Ordinal)
                        || path == sourceLayoutPath
                        || path.EndsWith($"/{AppPaths.TaskSettingsFileName}", StringComparison.Ordinal)
                        || path.StartsWith(pdfFolderPrefix, StringComparison.Ordinal)
                    )
                    {
                        continue;
                    }

                    if (
                        TextContent.TryDecode(file.Bytes.Span, out var decoded)
                        && decoded.Value.Contains(literal, StringComparison.Ordinal)
                    )
                    {
                        return file.Path;
                    }
                }
            }

            foreach (var cs in codeFiles)
            {
                if (cs.Root.ToFullString().Contains(literal, StringComparison.Ordinal))
                    return cs.Path;
            }

            return null;
        }

        private string? FindDataType(string name, bool isTask)
        {
            if (IsPlainFolderName(name) && SettingsByFolder.TryGetValue(name, out var settingsFile))
            {
                var parser = new V9UiSettingsParser(settingsFile.Document);
                if (parser.TryParse(out var settings, out _) && settings.DefaultDataType is { Length: > 0 } dataType)
                    return dataType;
            }

            if (LayoutSetsFile is null)
                return null;

            var set = isTask
                ? _parsedSets.FirstOrDefault(s => s.Tasks.Contains(name))
                : _parsedSets.FirstOrDefault(s => s.Id == name);
            return string.IsNullOrWhiteSpace(set?.DataType) ? null : set.DataType;
        }

        private static string FolderOf(AppPath path) => SplitFolderAndRelative(path).Folder;

        private static (string Folder, string Relative) SplitFolderAndRelative(AppPath path)
        {
            var rest = path.Value[(AppPaths.Ui.Length + 1)..];
            var slash = rest.IndexOf('/');
            return (rest[..slash], rest[(slash + 1)..]);
        }
    }
}
