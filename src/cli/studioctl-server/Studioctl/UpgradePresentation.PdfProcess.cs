using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.PdfServiceTaskMigration;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private static string? PdfProcessText(UpgradeFinding finding)
    {
        var taskId = finding.Subject;
        return (finding.Code, finding.Detail) switch
        {
            ("pdf.processCount", PdfProcessCount processes) =>
                $"process.bpmn contains {processes.Count} <process> element(s) (expected exactly 1); skipped "
                    + "automatic PDF service task insertion - please add the 'pdf' service task(s) manually.",
            ("pdf.reviewDiagram", _) =>
                "The process has a BPMN diagram. Diagram shapes for the inserted PDF service task(s) were "
                    + "added below the task or gateway each follows, with best-effort placement - open the process "
                    + "in Altinn Studio Designer to auto-arrange the layout if desired.",
            ("pdf.sourceCount", PdfSourceCount matchingTasks) => matchingTasks.Count == 0
                ? $"Task '{taskId}' was not found in the process file. Skipped PDF service task insertion."
                : $"The id '{taskId}' occurs {matchingTasks.Count} times in the process file. Skipped PDF "
                    + "service task insertion - please make the ids unique and add a 'pdf' service task "
                    + "manually.",
            ("pdf.invalidSource", PdfSourceElement element) =>
                $"The id '{taskId}' in applicationmetadata.json refers to a <{element.Name}>, not a task, "
                    + "in the process file. Skipped PDF service task insertion - please verify the taskId and add "
                    + "a 'pdf' service task manually.",
            ("pdf.outgoingFlows", OutgoingFlows outgoingFlows) =>
                $"Task '{taskId}' has {outgoingFlows.Count} outgoing sequence flows (expected exactly 1). "
                    + "Skipped automatic PDF service task insertion - please add a 'pdf' service task manually.",
            ("pdf.alreadyPresent", _) =>
                $"An element with id '{PdfProcessRewriter.PdfTaskIdFor(taskId)}' already exists; treating task '{taskId}' as already migrated.",
            ("pdf.taskIdCollision", _) =>
                $"An element with id '{PdfProcessRewriter.PdfTaskIdFor(taskId)}' already exists but is not a PDF service task. Skipped PDF "
                    + "service task insertion - please resolve the id collision and add a 'pdf' service task manually.",
            ("pdf.chooseGatewayBranch", PdfGateway unsupported) =>
                $"Gateway '{unsupported.GatewayId}' after task '{taskId}' routes on gatewayAction, which a PDF "
                    + "service task between them would replace with its own action. Skipped PDF service task "
                    + $"insertion - add a 'pdf' service task '{PdfProcessRewriter.PdfTaskIdFor(taskId)}' {PdfRenderingMode(taskId, unsupported.UsesCustomLayout)} on the "
                    + $"branch of '{unsupported.GatewayId}' that should produce the PDF.",
            ("pdf.flowIdCollision", PdfFlowConflict conflict) =>
                $"A sequence flow id '{conflict.FlowId}' already exists. Skipped PDF service task insertion to avoid a "
                    + "duplicate id - please resolve the collision and add a 'pdf' service task manually.",
            ("pdf.signBranch", PdfGateway gateway) =>
                $"Put PDF service task '{PdfProcessRewriter.PdfTaskIdFor(taskId)}' on the sign branch of gateway '{gateway.GatewayId}', which "
                    + $"routes on gatewayAction after signing task '{taskId}'. As in v8, signing makes the PDF and "
                    + "rejecting does not.",
            ("pdf.unknownGatewayModel", GatewayDataType missing) =>
                $"Gateway '{taskId}' evaluates expressions and previously inferred its data model "
                    + $"from task '{missing.SourceTaskId}', which the inserted PDF service task now precedes. The "
                    + "data type could not be determined from applicationmetadata.json - please set "
                    + "<altinn:connectedDataTypeId> on the gateway manually.",
            ("pdf.pinnedGatewayModel", GatewayDataType binding) =>
                $"Gateway '{taskId}' evaluates expressions and previously inferred its data model "
                    + $"from task '{binding.SourceTaskId}', which the inserted PDF service task now precedes. Set "
                    + $"<altinn:connectedDataTypeId>{binding.DataTypeId}</altinn:connectedDataTypeId> on the "
                    + "gateway to preserve that behavior - adjust it if the gateway expressions target "
                    + "a different data model.",
            ("pdf.missingShape", MissingDiagramShape shape) =>
                $"Could not find a diagram shape for {(shape.SourceIsGateway ? "gateway" : "task")} '{taskId}', so the diagram in process.bpmn is out of "
                    + $"date; skipped adding a shape for '{shape.ServiceTaskId}'. The process is valid but the diagram is "
                    + "incomplete - regenerate the layout in Designer.",
            _ => null,
        };
    }

    private static string PdfRenderingMode(string taskId, bool custom) =>
        custom
            ? $"with the layout set Altinn Studio uses for a custom PDF ({V9MigrationDocs.Pdf}), not autoPdfTaskIds,"
            : $"with autoPdfTaskIds '{taskId}'";
}
