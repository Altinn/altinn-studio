using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.EFormidlingServiceTaskMigration;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private static string? EFormidlingText(UpgradeFinding finding) =>
        (finding.Code, finding.Detail) switch
        {
            ("eformidling.unknownMetadataFields", EFormidlingFields fields) =>
                $"The eFormidling block contains unrecognized property{(fields.Names.Count == 1 ? "y" : "ies")} "
                    + $"[{string.Join(", ", fields.Names)}] that will not be migrated.",
            ("eformidling.invalidMetadataRewrite", EFormidlingCleanupIssue { Failure: { } error }) =>
                $"Removing the eFormidling block from {finding.Subject} would produce invalid "
                    + $"JSON ({ProcessDiagnostic(error)}). Left the file unchanged - please remove the block manually.",
            ("eformidling.retainedMetadataBlock", _) =>
                $"Found the eFormidling block on a line with unexpected formatting in "
                    + $"{finding.Subject}; left it in place - please remove the block manually.",
            ("eformidling.invalidSecurityLevel", EFormidlingValue raw) =>
                $"The eFormidling securityLevel value ({raw.Json}) is not a number and was not migrated.",
            ("eformidling.invalidDataTypes", _) =>
                "The eFormidling dataTypes value is not an array and was not migrated.",
            ("eformidling.invalidDataType", EFormidlingValue raw) =>
                $"An eFormidling dataTypes entry ({raw.Json}) is not a string; skipped.",
            ("eformidling.unmappedEnvironment", UnmappedEnvironment environment) =>
                $"{Path.GetFileName(finding.Evidence[0].Path)} sets AppSettings:EnableEFormidling to {environment.Enabled} but the "
                    + $"'{environment.Name}' environment does not map to a known Altinn hosting environment. "
                    + "The value was ignored - adjust <altinn:disabled> on the eFormidling service task "
                    + "manually if needed.",
            ("eformidling.conflictingEnvironment", _) =>
                $"Multiple appsettings files disagree about AppSettings:EnableEFormidling for the "
                    + $"'{finding.Subject}' hosting environment. Treated it as enabled - adjust <altinn:disabled> on "
                    + "the eFormidling service task manually if needed.",
            ("eformidling.retainedGate", _) => $"Found EnableEFormidling on a line with unexpected formatting in "
                + $"{finding.Subject} (line {finding.Evidence[0].Line}); left it in place - the setting has no "
                + "effect in v9 and can be removed manually.",
            ("eformidling.invalidGateRewrite", EFormidlingCleanupIssue { Failure: { } error }) =>
                $"Removing EnableEFormidling from {finding.Subject} would produce invalid JSON "
                    + $"({ProcessDiagnostic(error)}). Left the file unchanged - the setting has no effect in v9 and can be "
                    + "removed manually.",
            ("eformidling.unreadableAppSettings", ProcessReadFailure error) =>
                $"Could not parse {finding.Subject} ({ProcessDiagnostic(error)}); ignored it.",
            ("eformidling.invalidGate", EFormidlingValue raw) =>
                $"AppSettings:EnableEFormidling in {finding.Subject} has an unexpected value "
                    + $"({raw.Json}); treated it as unset.",
            ("eformidling.missingSourceTask", _) =>
                $"Task '{finding.Subject}' (the legacy eFormidling sendAfterTaskId) was not found in the "
                    + "process file. Skipped eFormidling service task insertion.",
            ("eformidling.outgoingFlows", OutgoingFlows anchorFlows) =>
                $"Task '{finding.Subject}' has {anchorFlows.Count} outgoing sequence flows (expected exactly 1). "
                    + "Skipped automatic eFormidling service task insertion - please add an 'eFormidling' "
                    + "service task manually.",
            ("eformidling.alreadyPresent", EFormidlingTask task) =>
                $"Task '{finding.Subject}' already migrated to '{task.Id}'.",
            ("eformidling.conflictingTask", EFormidlingTask task) =>
                $"The existing element '{task.Id}' does not match the expected eFormidling service task "
                    + $"after '{task.Anchor}'. Check its placement and configuration before removing the legacy settings.",
            ("eformidling.flowCollision", _) =>
                $"The flow id '{finding.Subject}' is already in use. Resolve the collision before rerunning.",
            ("eformidling.reviewDiagram", _) =>
                "The process has a BPMN diagram. The diagram shape for the inserted eFormidling service task "
                    + "was added below its source task with best-effort placement - open the process in Altinn "
                    + "Studio Designer to auto-arrange the layout if desired.",
            ("eformidling.missingRequiredFields", EFormidlingFields fields) =>
                $"The legacy eFormidling configuration is missing value(s) the v9 service task requires: "
                    + $"[{string.Join(", ", fields.Names)}]. The service task was added without them and "
                    + "will fail configuration validation at runtime - set the missing "
                    + "<altinn:eFormidlingConfig> element(s) in process.bpmn.",
            ("eformidling.existingTasks", _) =>
                $"The process already contains eFormidling service task(s) [{ProcessTaskIds(finding)}]. "
                    + "The legacy configuration in applicationmetadata.json would have sent a shipment in "
                    + "addition to those tasks, so a migrated service task was still inserted - remove one of "
                    + "them if a single shipment is intended.",
            ("eformidling.unknownGatewayModel", GatewayDataType model) =>
                $"Gateway '{finding.Subject}' evaluates expressions and previously inferred its data model "
                    + $"from task '{model.SourceTaskId}', which the inserted eFormidling service task now "
                    + "precedes. The task's UI settings name no data model, so nothing was pinned - set "
                    + "<altinn:connectedDataTypeId> on the gateway if its expressions read the data model "
                    + "without naming a data type.",
            ("eformidling.pinnedGatewayModel", GatewayDataType model) =>
                $"Gateway '{finding.Subject}' evaluates expressions and previously inferred its data model "
                    + $"from task '{model.SourceTaskId}', which the inserted eFormidling service task now "
                    + $"precedes. Set <altinn:connectedDataTypeId>{model.DataTypeId}</altinn:connectedDataTypeId> "
                    + "on the gateway, the data model of the task's UI settings (its layout set in v8), to "
                    + "preserve that behavior.",
            ("eformidling.missingShape", MissingDiagramShape shape) =>
                $"Could not find a diagram shape for task '{finding.Subject}'; skipped adding a shape for "
                    + $"'{shape.ServiceTaskId}'. The process is valid but the diagram is incomplete - regenerate the "
                    + "layout in Designer.",
            ("eformidling.missingMetadata", _) =>
                "Could not find config/applicationmetadata.json; skipped eFormidling migration.",
            ("eformidling.emptyBlock", _) =>
                "Removed an empty legacy eFormidling block from applicationmetadata.json; no eFormidling "
                    + "service task was added.",
            ("eformidling.disabled", _) =>
                "AppSettings:EnableEFormidling was not enabled in any appsettings file, so the legacy "
                    + "configuration never sent a shipment. The migrated service task carries the "
                    + "configuration but is <altinn:disabled> - remove the disabled element in process.bpmn "
                    + "to activate it.",
            ("eformidling.disabledEnvironments", EFormidlingGate gate) =>
                "AppSettings:EnableEFormidling differed per environment. The migrated service task mirrors "
                    + $"that with <altinn:disabled env=\"...\"> element(s) for "
                    + $"[{string.Join(", ", gate.DisabledEnvironments())}] - review them in process.bpmn.",
            ("eformidling.droppedServiceId", EFormidlingServiceId service) =>
                $"The legacy eFormidling serviceId ('{service.Id}') has no equivalent in the v9 service "
                    + "task configuration and was dropped - the eFormidling integration point resolves the "
                    + "service from the receiver's capabilities.",
            ("eformidling.missingRegistration", _) =>
                "Could not find an eFormidling registration in the app's C# code. The v9 eFormidling "
                    + "service task fails at runtime without it - make sure Program.cs registers the services "
                    + "with AddEFormidling().WithMetadata<T>() (and that T implements IEFormidlingMetadata).",
            ("eformidling.missingSourceTaskId", _) =>
                "The legacy eFormidling configuration has no sendAfterTaskId, so there is no task to attach "
                    + "the eFormidling service task to (the legacy backend never sent a shipment for this "
                    + "configuration). Left applicationmetadata.json unchanged - add an 'eFormidling' service "
                    + "task manually or remove the eFormidling block.",
            ("eformidling.missingProcess", _) =>
                "applicationmetadata.json configures legacy eFormidling, but config/process/process.bpmn "
                    + "was not found; cannot add the eFormidling service task. Left applicationmetadata.json "
                    + "unchanged.",
            ("eformidling.insertTask", _) =>
                "Left the eFormidling block in applicationmetadata.json unchanged because the eFormidling "
                    + "service task could not be inserted automatically. Add the service task manually (or fix "
                    + "the process) and re-run the upgrade to strip the block.",
            ("eformidling.finishCleanup", _) =>
                "eFormidling service task migration needs manual follow-up. Review the warnings above.",
            _ => null,
        };
}
