using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>A source task's custom PDF layout declaration (<c>pages.pdfLayoutName</c>) and its UI settings.</summary>
internal sealed record PdfCustomSource(
    string FolderName,
    string PdfTaskFolderName,
    string PdfLayoutName,
    string? DefaultDataType,
    string? Schema,
    V9UiPages Pages,
    OpenFile<FormsUiSettingsDocument> SettingsFile,
    bool RetainForLayoutMigration = false
);

/// <summary>The planned UI folder for a PDF service task with a custom PDF layout.</summary>
internal sealed record PdfPlannedTaskUi(PdfCustomSource Source, PdfPlannedUi Ui);

/// <summary>How a custom PDF layout is placed into the PDF service task's own UI folder.</summary>
internal abstract record PdfPlannedUi
{
    public virtual Dictionary<string, byte[]>? Files => null;

    public sealed record OwnLayoutSet(Dictionary<string, byte[]> PlannedFiles, PdfLayoutRetargetingResult Retargeting)
        : PdfPlannedUi
    {
        public override Dictionary<string, byte[]> Files => PlannedFiles;
    }

    public sealed record TaskFolderCopy(Dictionary<string, byte[]> PlannedFiles, ValueList<string> Blockers)
        : PdfPlannedUi
    {
        public override Dictionary<string, byte[]> Files => PlannedFiles;
    }

    public sealed record Unresolved(Finding Finding) : PdfPlannedUi;
}

/// <summary>
/// Resolves custom PDF layouts (<c>pages.pdfLayoutName</c>), plans and writes either a standalone PDF layout set or a
/// copied task folder, re-reviews copied folders on subsequent runs, and reports the corresponding findings.
/// </summary>
internal static class PdfUiPlanner
{
    private const string SettingsSchema = "https://altinncdn.no/schemas/json/layout/layoutSettings.schema.v1.json";
    private const string PdfGuide = "https://docs.altinn.studio/nb/altinn-studio/v8/guides/development/pdf";

    private abstract record SourceLayout
    {
        public sealed record Automatic : SourceLayout;

        public sealed record Custom(PdfCustomSource Source) : SourceLayout
        {
            public string FolderName => Source.FolderName;
            public string PdfTaskFolderName => Source.PdfTaskFolderName;
            public string PdfLayoutName => Source.PdfLayoutName;
            public OpenFile<FormsUiSettingsDocument> SettingsFile => Source.SettingsFile;
        }

        public sealed record Unresolved(Finding Finding) : SourceLayout;
    }

    public static Dictionary<string, PdfPlannedTaskUi> PlanTasks(
        MigrationRun run,
        FormsProcessDocument process,
        IReadOnlyList<(string TaskId, string? DataTypeId)> tasks,
        PdfUiIndex uiIndex,
        HashSet<string> blockedTasks
    )
    {
        var pdfTaskUis = new Dictionary<string, PdfPlannedTaskUi>(StringComparer.Ordinal);
        foreach (var (taskId, dataTypeId) in tasks)
        {
            run.Token.ThrowIfCancellationRequested();
            switch (ResolveSourcePdfLayout(taskId, uiIndex))
            {
                case SourceLayout.Unresolved unresolved:
                    run.Report(unresolved.Finding);
                    blockedTasks.Add(taskId);
                    break;
                case SourceLayout.Custom custom when PdfProcessPlanner.HasPdfServiceTaskFor(process, taskId):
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
                    if (plannedUi is PdfPlannedUi.Unresolved unresolvedUi)
                    {
                        run.Report(unresolvedUi.Finding);
                        blockedTasks.Add(taskId);
                    }
                    else
                    {
                        pdfTaskUis[taskId] = new PdfPlannedTaskUi(custom.Source, plannedUi);
                    }

                    break;
            }
        }

        return pdfTaskUis;
    }

    public static List<string> WritePlannedFolders(
        MigrationRun run,
        RawEdit uiFiles,
        ValueList<string> insertedTasks,
        Dictionary<string, PdfPlannedTaskUi> pdfTaskUis,
        PdfUiIndex uiIndex
    )
    {
        var writtenTasks = new List<string>();
        foreach (var taskId in insertedTasks)
        {
            if (pdfTaskUis.TryGetValue(taskId, out var planned) && planned.Ui.Files is { } plannedFiles)
            {
                WritePlannedFolder(run, uiFiles, planned.Source.PdfTaskFolderName, plannedFiles, uiIndex);
                writtenTasks.Add(taskId);
            }
        }

        return writtenTasks;
    }

    public static void FinalizeWrittenTasks(
        MigrationRun run,
        List<string> writtenTasks,
        Dictionary<string, PdfPlannedTaskUi> pdfTaskUis,
        PdfUiIndex uiIndex,
        ValueList<CSharpSource> codeFiles
    )
    {
        foreach (var taskId in writtenTasks)
        {
            var (source, ui) = pdfTaskUis[taskId];
            var removal = PdfSourceLayoutRemover.Remove(run, source, uiIndex, codeFiles);
            var sourceFolder = $"{AppPaths.Ui}/{source.FolderName}";
            var destinationFolder = $"{AppPaths.Ui}/{source.PdfTaskFolderName}";
            var name = source.PdfLayoutName;
            switch (ui)
            {
                case PdfPlannedUi.OwnLayoutSet layoutSet:
                    run.Report(
                        Finding.Warning(
                            "pdf.createdLayoutSet",
                            $"Task '{taskId}' renders its PDF from the custom layout '{name}' (pages.pdfLayoutName), "
                                + "which a PDF service task in automatic mode (autoPdfTaskIds) would ignore. Gave PDF service task "
                                + $"'{PdfProcessPlanner.PdfTaskIdFor(taskId)}' a layout set of its own in "
                                + $"{destinationFolder}, as Altinn Studio sets up a custom PDF: "
                                + $"layouts/{name}.json, with its summaries pointing at task '{taskId}' (target.taskId), "
                                + $"and no pages, so the app shows its own waiting view while the PDF is created. {PdfSourceLayoutRemover.DescribeChange(sourceFolder, name, removal)}",
                            [SettingsEvidence(source.SettingsFile.Path)]
                        )
                    );
                    if (layoutSet.Retargeting is { ConvertedSummaries.Count: > 0 } converted)
                    {
                        var layoutPath = AppPath.Parse($"{destinationFolder}/{AppPaths.LayoutsFolderName}/{name}.json");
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
                            Finding.Warning("pdf.convertedSummaries", message, [new Evidence(layoutPath, 0, "Summary")])
                        );
                    }

                    break;
                case PdfPlannedUi.TaskFolderCopy copy:
                    var destSettings = AppPath.Parse($"{destinationFolder}/{AppPaths.TaskSettingsFileName}");
                    run.Report(
                        Finding.Manual(
                            "pdf.reviewCopiedFolder",
                            $"Task '{taskId}' renders its PDF from the custom layout '{name}' (pages.pdfLayoutName), "
                                + $"which refers to content only the task's own folder has: {FormatBlockers(copy.Blockers)}. So that the PDF "
                                + $"keeps working, copied {sourceFolder} to "
                                + $"{destinationFolder}, with an empty pages.order, which PDF service task "
                                + $"'{PdfProcessPlanner.PdfTaskIdFor(taskId)}' renders the PDF from. {PdfSourceLayoutRemover.DescribeChange(sourceFolder, name, removal)} "
                                + ReplaceCopy(taskId, name),
                            [SettingsEvidence(destSettings)]
                        )
                    );
                    break;
            }
        }
    }

    public static void ReviewCopiedFolders(MigrationRun run, FormsProcessDocument process, PdfUiIndex uiIndex)
    {
        if (uiIndex.LayoutSetsFile is not null)
            return;

        foreach (var taskId in PdfProcessPlanner.CustomPdfSources(process))
        {
            if (!PdfUiIndex.IsPlainFolderName(taskId))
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
                || !PdfUiIndex.IsPlainFolderName(layoutName)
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
            else if (string.IsNullOrWhiteSpace(settings.DefaultDataType))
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

    private static SourceLayout ResolveSourcePdfLayout(string taskId, PdfUiIndex uiIndex)
    {
        if (!PdfUiIndex.IsPlainFolderName(taskId))
            return new SourceLayout.Automatic();

        if (uiIndex.LayoutSetsFile is { } layoutSetsFile)
            return ResolveFromLayoutSets(layoutSetsFile, taskId, uiIndex);

        return ResolveFromFolder(taskId, taskId, uiIndex);
    }

    private static SourceLayout ResolveFromLayoutSets(
        ReadFile<FormsLayoutSetsDocument> layoutSetsFile,
        string taskId,
        PdfUiIndex uiIndex
    )
    {
        var set = uiIndex.FirstLayoutSetForTask(taskId);
        if (set is null || !PdfUiIndex.IsPlainFolderName(set.Id))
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

    private static SourceLayout ResolveFromFolder(string folderName, string taskId, PdfUiIndex uiIndex)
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
            new PdfCustomSource(
                folderName,
                PdfProcessPlanner.PdfTaskIdFor(taskId),
                pdfLayoutName,
                string.IsNullOrWhiteSpace(settings.DefaultDataType) ? null : settings.DefaultDataType,
                settings.Schema,
                pages,
                settingsFile
            )
        );
    }

    private static PdfPlannedUi PlanPdfTaskUi(
        string taskId,
        string? taskDataType,
        SourceLayout.Custom custom,
        PdfUiIndex uiIndex
    )
    {
        var source = custom.Source;
        var layoutsFolder = $"{AppPaths.Ui}/{source.FolderName}/{AppPaths.LayoutsFolderName}";
        if (
            !PdfUiIndex.IsPlainFolderName(source.PdfLayoutName)
            || !uiIndex.TryGetLayout(source.FolderName, source.PdfLayoutName, out var layoutFile)
        )
        {
            return new PdfPlannedUi.Unresolved(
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
        var dataType = string.IsNullOrWhiteSpace(source.DefaultDataType) ? taskDataType : source.DefaultDataType;
        var blockers = retargeting.Blockers;
        if (dataType is null)
            blockers = [.. blockers, "no data model is known for the task (its settings have no defaultDataType)"];

        PdfPlannedUi planned;
        if (blockers.Count > 0 || dataType is null)
        {
            var files = BuildTaskFolderCopy(source, uiIndex);
            planned = new PdfPlannedUi.TaskFolderCopy(files, blockers);
        }
        else
        {
            var settingsContent = BuildPdfTaskSettings(source, dataType);
            var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                [AppPaths.TaskSettingsFileName] = settingsContent.Encode(),
                [$"{AppPaths.LayoutsFolderName}/{source.PdfLayoutName}.json"] = retargetEdit.ToContent().Encode(),
            };
            planned = new PdfPlannedUi.OwnLayoutSet(files, retargeting);
        }

        if (planned.Files is { } plannedFiles && !uiIndex.CanWriteFolder(source.PdfTaskFolderName, plannedFiles))
        {
            var destinationFolder = $"{AppPaths.Ui}/{source.PdfTaskFolderName}";
            return new PdfPlannedUi.Unresolved(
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

    private static TextContent BuildPdfTaskSettings(PdfCustomSource source, string dataType)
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

    private static Dictionary<string, byte[]> BuildTaskFolderCopy(PdfCustomSource source, PdfUiIndex uiIndex)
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
        PdfUiIndex uiIndex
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

    private static Evidence SettingsEvidence(AppPath path) => new(path, 0, "pages.pdfLayoutName");

    private static string FormatBlockers(IEnumerable<string> blockers) => string.Join("; ", blockers);

    private static string ReplaceCopy(string taskId, string layout) =>
        "Replace the copy with the layout set "
        + $"Altinn Studio uses for a custom PDF ({PdfGuide}): keep only layouts/{layout}.json "
        + "and an empty pages.order (keep pdfLayoutName and defaultDataType); point each Summary2 at task "
        + $"'{taskId}' with target.taskId, replace Summary components "
        + "with Summary2, and rework what is listed above.";
}
