using System.Security;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.Domain.App;
using static Altinn.Studio.Cli.Upgrade.v8Tov9.SubformPdfConfigMigration;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private static string? SubformPdfText(UpgradeFinding finding)
    {
        var taskId = finding.Subject;
        var process = AppPaths.ProjectRelative(AppPaths.Process);
        return (finding.Code, finding.Detail) switch
        {
            ("pdf.unreadableSubformTasks", ProcessReadFailure error) =>
                $"Could not read {process} ({ProcessDiagnostic(error)}); skipped the subform PDF task migration. Fix the file "
                    + "and run the upgrade again.",
            ("pdf.pendingSubformLayouts", _) =>
                $"Left the subform PDF task(s) [{ProcessTaskIds(finding)}] unchanged, because "
                    + "layout-sets.json is still there. Resolve what kept it, then run the upgrade again.",
            ("pdf.invalidSubformRewrite", ProcessReadFailure error) =>
                $"Rewriting the subform PDF tasks would make {process} invalid ({ProcessDiagnostic(error)}); left it unchanged. "
                    + $"Replace {ComponentIdName} and {DataTypeIdName} in each subformPdfConfig with {UiFolderName}, "
                    + "the UI folder of the subform.",
            ("pdf.updatedSubformTask", SubformTaskChange change) => SubformTaskText(taskId, change),
            ("pdf.subformMetadataKey", _) =>
                $"The PDFs that subform PDF task(s) [{ProcessTaskIds(finding)}] create carry the "
                    + $"metadata key {UiFolderName}, with the subform's UI folder, instead of {ComponentIdName}. Update "
                    + $"any system that receives these PDFs and reads {ComponentIdName}.",
            ("pdf.invalidSubformConfig", _) =>
                $"Left subform PDF task '{taskId}' unchanged, because its subformPdfConfig does not have exactly one "
                    + $"{ComponentIdName}, at most one {DataTypeIdName} and no {UiFolderName}. {SubformManualFix(taskId)}",
            ("pdf.unreadableSubformPages", _) =>
                $"Left subform PDF task '{taskId}' unchanged because its component could not be verified. Check {string.Join(", ", finding.Evidence.Skip(1).Select(site => site.Path))} and run the upgrade again.",
            ("pdf.unresolvedSubformComponent", SubformCopies copies) =>
                $"Left subform PDF task '{taskId}' unchanged, because ui/{taskId}/layouts has "
                    + (
                        copies.Count == 0
                            ? "no"
                            : copies.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    )
                    + $" Subform component with id '{copies.ComponentId}', so the subform's UI folder is unknown. {SubformManualFix(taskId)}",
            ("pdf.invalidSubformFolder", SubformFolder folder) =>
                $"Left subform PDF task '{taskId}' unchanged, because the Subform component '{folder.ComponentId}' in "
                    + $"ui/{taskId} has layoutSet '{folder.Folder}', which is not a UI folder. {SubformManualFix(taskId)}",
            ("pdf.unreadableSubformSettings", SubformFolder folder) =>
                $"Left subform PDF task '{taskId}' unchanged because ui/{folder.Folder}/Settings.json is unreadable "
                    + "or contains ambiguous declarations. Correct the settings and run the upgrade again.",
            ("pdf.reviewSubformDataType", SubformDataType model) => $"Subform PDF task '{taskId}' had "
                + (
                    string.IsNullOrEmpty(model.Previous)
                        ? $"no {DataTypeIdName}, and"
                        : $"{DataTypeIdName} '{model.Previous}', but"
                )
                + $" ui/{model.Folder}/Settings.json has "
                + (model.Default is null ? "no defaultDataType" : $"defaultDataType '{model.Default}'")
                + ". In v9 the task creates a PDF for each data element of the folder's defaultDataType, so set it to the "
                + "subform's data type.",
            ("pdf.rewriteSubformLines", SubformFolder folder) =>
                $"Left subform PDF task '{taskId}' unchanged, because its {ComponentIdName} or {DataTypeIdName} "
                    + $"does not sit alone on a line of {process}. Replace both with "
                    + $"<altinn:{UiFolderName}>{SecurityElement.Escape(folder.Folder)}</altinn:{UiFolderName}>, and "
                    + $"remove ui/{taskId} unless its pages are wanted while the task runs.",
            _ => null,
        };
    }

    private static string SubformManualFix(string taskId) =>
        $"In its subformPdfConfig, replace {ComponentIdName} and {DataTypeIdName} with "
        + $"<altinn:{UiFolderName}>, naming the UI folder of the subform, and remove the Subform component "
        + $"from ui/{taskId}, which v9 does not use.";

    private static string SubformTaskText(string taskId, SubformTaskChange change)
    {
        var added = new List<string>();
        if (change.Settings.AddedType)
            added.Add("\"type\": \"subform\"");
        if (change.Settings.AddedDefaultDataType is { } model)
            added.Add($"\"defaultDataType\": \"{model}\"");

        return $"Subform PDF task '{taskId}' now names the subform's UI folder '{change.Folder}' in "
            + $"{UiFolderName}, instead of the Subform component '{change.ComponentId}' in "
            + $"{ComponentIdName} and the data type in {DataTypeIdName}. The data type is the folder's "
            + "defaultDataType."
            + (added.Count == 0 ? "" : $" Added {string.Join(" and ", added)} to ui/{change.Folder}/Settings.json.")
            + (
                change.CopiesRemoved > 0
                    ? $" Removed the Subform component from ui/{taskId}, which v9 does not use."
                    : ""
            );
    }
}
