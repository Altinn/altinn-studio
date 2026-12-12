using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.PdfServiceTaskMigration;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private static string? PdfText(UpgradeFinding finding)
    {
        if (!finding.Code.StartsWith("pdf.", StringComparison.Ordinal))
            return null;
        var taskId = finding.Subject;
        return (finding.Code, finding.Detail) switch
        {
            ("pdf.missingMetadata", _) =>
                "Could not find config/applicationmetadata.json; skipped PDF service task migration.",
            ("pdf.invalidMetadataEncoding", _) =>
                "config/applicationmetadata.json is not valid UTF-8 (it may use a legacy encoding such as "
                    + "ISO-8859-1); skipped PDF service task migration. Convert the file to UTF-8 and re-run "
                    + "the upgrade.",
            ("pdf.invalidMetadataJson", _) =>
                "config/applicationmetadata.json is not valid JSON; skipped PDF service task "
                    + "migration. Fix the file and re-run the upgrade.",
            ("pdf.unboundModel", UnboundPdfModel model) =>
                $"DataType '{model.DataType ?? "<unknown>"}' has enablePdfCreation but no taskId; this was a no-op in "
                    + "the legacy backend, so no PDF service task was added.",
            ("pdf.insertTasks", PendingPdfTasks pending) =>
                $"Could not insert the PDF service task(s) for [{string.Join(", ", pending.TaskIds)}] "
                    + "automatically, so these tasks generate no PDF in v9. Left applicationmetadata.json "
                    + "unchanged. Resolve the problems reported above (or add the service task(s) manually) "
                    + "and re-run the upgrade.",
            ("pdf.missingProcess", _) =>
                "applicationmetadata.json enables PDF creation, but config/process/process.bpmn was not "
                    + "found; cannot add PDF service task(s). Left applicationmetadata.json unchanged.",
            ("pdf.invalidProcessEncoding", _) =>
                "config/process/process.bpmn is not valid UTF-8 (it may use a legacy encoding such as "
                    + "ISO-8859-1); cannot add PDF service task(s). Left applicationmetadata.json unchanged. "
                    + "Convert the file to UTF-8 and re-run the upgrade.",
            ("pdf.invalidProcessXml", ProcessReadFailure error) =>
                $"config/process/process.bpmn is not valid XML ({ProcessDiagnostic(error)}); cannot add PDF service "
                    + "task(s). Left applicationmetadata.json unchanged. Fix the file and re-run the upgrade.",
            ("pdf.noCreatedModels", PdfModels models) =>
                $"Skipped PDF service task insertion after task '{taskId}': v8 made its PDF only when the instance had "
                    + $"{ElementsOf(models.DataTypes)}, and nothing in the app creates one.",
            ("pdf.reviewCreation", PdfModels models) =>
                $"PDF service task '{PdfProcessRewriter.PdfTaskIdFor(taskId)}' may be unwanted: v8 made the PDF of task "
                    + $"'{taskId}' only when the instance had {ElementsOf(models.DataTypes)}, and only the app's code may create one, "
                    + "where it creates data elements of a data type that is not a constant: "
                    + $"{string.Join(", ", models.CreationSites.Select(Location).Distinct())}. If nothing creates one, remove "
                    + "the PDF service task from the process.",
            _ => PdfProcessText(finding) ?? PdfLayoutText(finding) ?? SubformPdfText(finding),
        };
    }

    private static string ElementsOf(IReadOnlyList<string> dataTypes) =>
        $"a {string.Join(" or ", dataTypes.Select(dataType => $"'{dataType}'"))} element";

    private static string? PdfLayoutText(UpgradeFinding finding)
    {
        var taskId = finding.Subject;
        return (finding.Code, finding.Detail) switch
        {
            ("pdf.pendingLayoutSet", PdfLayoutSet layout) =>
                $"Task '{taskId}' renders its PDF from the custom layout '{layout.Name}' (pages.pdfLayoutName "
                    + $"in layout set '{layout.LayoutSetId}'), and its PDF service task needs a layout set of its own, made "
                    + "from the task's folder. Layout sets have not been moved to task folders yet, so skipped PDF "
                    + "service task insertion - finish the layout-set migration and re-run the upgrade.",
            ("pdf.ambiguousSettings", _) =>
                $"{finding.Evidence[0].Path} must contain one settings object without duplicate or ambiguous "
                    + $"declarations. Skipped PDF service task insertion for '{taskId}' until the file is fixed.",
            ("pdf.invalidLayoutName", _) =>
                $"pages.pdfLayoutName in {finding.Evidence[0].Path} is not a string, so it is unknown which "
                    + $"layout task '{taskId}' renders its PDF from. Skipped PDF service task insertion - set it "
                    + "to the name of the PDF layout (or remove it) and re-run the upgrade.",
            ("pdf.invalidSettingsEncoding", _) =>
                $"{finding.Evidence[0].Path} cannot be read as UTF-8. Skipped PDF service task insertion for "
                    + $"'{taskId}' until the file is fixed.",
            ("pdf.unreadableSettings", ProcessReadFailure error) =>
                $"{finding.Evidence[0].Path} is not valid JSON ({ProcessDiagnostic(error)}), so it is unknown whether task '{taskId}' "
                    + "renders its PDF from a custom layout (pages.pdfLayoutName). Skipped PDF service task "
                    + "insertion - fix the file and re-run the upgrade.",
            ("pdf.missingLayout", PdfMissingLayout layout) =>
                $"pages.pdfLayoutName in {finding.Evidence[0].Path} names the layout '{layout.Name}', "
                    + $"which {layout.Folder} does not have, so "
                    + $"task '{taskId}' has no PDF layout to migrate. Skipped PDF service task insertion - set "
                    + "pdfLayoutName to the name of the PDF layout (or remove it) and re-run the upgrade.",
            ("pdf.unreadableLayout", ProcessReadFailure error) =>
                $"{finding.Evidence[0].Path} cannot be read ({ProcessDiagnostic(error)}), so the PDF layout of task '{taskId}' "
                    + "cannot be migrated. Skipped PDF service task insertion - fix the file and re-run the upgrade.",
            ("pdf.occupiedTaskFolder", PdfLayoutFolders folders) =>
                $"Task '{taskId}' renders its PDF from the custom layout '{folders.Name}' (pages.pdfLayoutName), "
                    + "so its PDF service task needs a layout set of its own in "
                    + $"{folders.Destination}, but that folder already exists with other "
                    + "content. Skipped PDF service task insertion - move that folder aside and re-run the upgrade.",
            ("pdf.existingTaskIgnoresLayout", PdfLayoutFolders folders) => ExistingPdfTaskIgnoresLayout(
                taskId,
                folders
            ),
            ("pdf.createdLayoutSet", PdfLayoutChange change) =>
                $"Task '{taskId}' renders its PDF from the custom layout '{change.Folders.Name}' (pages.pdfLayoutName), "
                    + "which a PDF service task in automatic mode (autoPdfTaskIds) would ignore. Gave PDF service task "
                    + $"'{PdfProcessRewriter.PdfTaskIdFor(taskId)}' a layout set of its own in "
                    + $"{change.Folders.Destination}, as Altinn Studio sets up a custom PDF: "
                    + $"layouts/{change.Folders.Name}.json, with its summaries pointing at task '{taskId}' (target.taskId), "
                    + $"and no pages, so the app shows its own waiting view while the PDF is created. {SourceLayoutChange(change.Folders, change.Original)}",
            ("pdf.convertedSummaries", PdfSummaries summaries) => ConvertedSummaries(
                finding.Evidence[0].Path,
                summaries
            ),
            ("pdf.reviewCopiedFolder", PdfFolderCopy { Original: { } original } copy) =>
                $"Task '{taskId}' renders its PDF from the custom layout '{copy.Folders.Name}' (pages.pdfLayoutName), "
                    + $"which refers to content only the task's own folder has: {Blockers(copy)}. So that the PDF "
                    + $"keeps working, copied {copy.Folders.Source} to "
                    + $"{copy.Folders.Destination}, with an empty pages.order, which PDF service task "
                    + $"'{PdfProcessRewriter.PdfTaskIdFor(taskId)}' renders the PDF from. {SourceLayoutChange(copy.Folders, original)} "
                    + ReplaceCopy(taskId, copy.Folders.Name),
            ("pdf.reviewCopiedFolder", PdfFolderCopy copy) =>
                $"The custom PDF layout '{copy.Folders.Name}' in {copy.Folders.Destination} still uses a copy "
                    + $"of {copy.Folders.Source}: {Blockers(copy)}. "
                    + ReplaceCopy(taskId, copy.Folders.Name),
            _ => null,
        };
    }

    private static string ConvertedSummaries(string file, PdfSummaries summaries)
    {
        var message =
            $"Converted the legacy Summary component(s) [{string.Join(", ", summaries.Components.Select(PdfComponentId))}] in "
            + $"{file} to Summary2, since Summary is deprecated and cannot show another task's components. They "
            + "summarize the same components, but may look different in the PDF, so review it.";
        if (summaries.ConvertedExcludedChildren)
            message += " excludedChildren became overrides that hide those children.";
        if (summaries.DroppedProperties.Count > 0)
            message +=
                $" Dropped {string.Join(", ", summaries.DroppedProperties)}, which Summary2 has no counterpart for.";
        return message;
    }

    private static string ReplaceCopy(string taskId, string layout) =>
        "Replace the copy with the layout set "
        + $"Altinn Studio uses for a custom PDF ({V9MigrationDocs.Pdf}): keep only layouts/{layout}.json "
        + "and an empty pages.order (keep pdfLayoutName and defaultDataType); point each Summary2 at task "
        + $"'{taskId}' with target.taskId, replace Summary components "
        + "with Summary2, and rework what is listed above.";

    private static string ExistingPdfTaskIgnoresLayout(string taskId, PdfLayoutFolders folders)
    {
        var pdfTaskId = PdfProcessRewriter.PdfTaskIdFor(taskId);
        return $"PDF service task '{pdfTaskId}' already exists without a layout set of its own, so it does not "
            + $"render the custom layout '{folders.Name}' (pages.pdfLayoutName in "
            + $"{folders.Source}) that task '{taskId}' rendered its PDF from before the "
            + $"upgrade. To keep that PDF, give it the layout set Altinn Studio uses for a custom PDF "
            + $"({V9MigrationDocs.Pdf}): {folders.Destination} with "
            + $"layouts/{folders.Name}.json, whose Summary2 components point at task '{taskId}' with "
            + "target.taskId (replace Summary components with Summary2), and a Settings.json with pdfLayoutName "
            + $"'{folders.Name}', an empty pages.order and defaultDataType. Then remove autoPdfTaskIds from "
            + $"'{pdfTaskId}'.";
    }

    private static string SourceLayoutChange(PdfLayoutFolders folders, PdfSourceChange change)
    {
        var what = $"pdfLayoutName and layouts/{folders.Name}.json";
        if (change.Disposition == PdfSourceDisposition.Removed)
            return $"Removed {what} from {folders.Source}, which the PDF no longer uses.";

        var settings = $"{folders.Source}/{AppPaths.TaskSettingsFileName}";
        var reason = change.Disposition switch
        {
            PdfSourceDisposition.RetainedLayoutSet =>
                "the task folder must still match its original layout set while the remaining bindings are resolved",
            PdfSourceDisposition.InvalidSettings => $"{settings} is not a JSON object",
            PdfSourceDisposition.ListedPage => $"'{folders.Name}' is one of the task's pages too",
            PdfSourceDisposition.Referenced => $"{change.Reference} refers to '{folders.Name}'",
            PdfSourceDisposition.UnsafeEdit =>
                $"pdfLayoutName cannot be removed from {settings} without changing the rest of it",
            _ => throw new ArgumentOutOfRangeException(nameof(change)),
        };
        return $"Kept {what} in {folders.Source}, which the PDF no longer uses, since {reason}.";
    }

    private static string Blockers(PdfFolderCopy copy) => string.Join("; ", copy.Blockers.Select(PdfBlockerText));

    private static string PdfComponentId(PdfLayoutOwner.Component component) =>
        component.Id ?? $"#{component.Position}";

    private static string PdfOwner(PdfLayoutOwner owner) =>
        owner switch
        {
            PdfLayoutOwner.Component component => $"component '{PdfComponentId(component)}'",
            PdfLayoutOwner.PageProperty page => $"the page's {page.Name}",
            _ => throw new ArgumentOutOfRangeException(nameof(owner)),
        };

    private static string PdfBlockerText(PdfLayoutBlocker blocker) =>
        blocker switch
        {
            PdfLayoutBlocker.Document(PdfLayoutIssue.MissingLayout) =>
                "the file is not a layout (it has no data.layout array)",
            PdfLayoutBlocker.Document(PdfLayoutIssue.InvalidEntry) => "an entry in data.layout is not a component",
            PdfLayoutBlocker.Document(PdfLayoutIssue.MissingTaskModel) =>
                "no data model is known for the task (its settings have no defaultDataType)",
            PdfLayoutBlocker.Document(PdfLayoutIssue.AmbiguousSettings) =>
                "the PDF settings contain ambiguous declarations",
            PdfLayoutBlocker.Document(PdfLayoutIssue.MissingDefaultDataType) =>
                "the PDF settings have no defaultDataType",
            PdfLayoutBlocker.Document(PdfLayoutIssue.UnconvertedSummaries) =>
                "its summaries still need to be converted or pointed at the source task",
            PdfLayoutBlocker.InvalidComponent(var component, PdfComponentIssue.InvalidTarget) =>
                $"{PdfOwner(component)} has a target that is not an object",
            PdfLayoutBlocker.InvalidComponent(var component, PdfComponentIssue.IncompleteSummary) =>
                $"{PdfOwner(component)} is a Summary without a componentRef, or with excludedChildren that are not ids",
            PdfLayoutBlocker.InvalidComponent(var component, PdfComponentIssue.MissingType) =>
                $"{PdfOwner(component)} has no type",
            PdfLayoutBlocker.UnsupportedComponent(var component, var type) =>
                $"{PdfOwner(component)} is a {type}, which the upgrade does not move out of a task folder",
            PdfLayoutBlocker.Reference(var owner, var page, null) =>
                $"{PdfOwner(owner)} refers to a {(page ? "page" : "component")} through an expression the upgrade cannot resolve",
            PdfLayoutBlocker.Reference(var owner, true, var name) => $"{PdfOwner(owner)} links to page '{name}'",
            PdfLayoutBlocker.Reference(var owner, false, var name) => $"{PdfOwner(owner)} refers to component '{name}'",
            _ => throw new ArgumentOutOfRangeException(nameof(blocker)),
        };
}
