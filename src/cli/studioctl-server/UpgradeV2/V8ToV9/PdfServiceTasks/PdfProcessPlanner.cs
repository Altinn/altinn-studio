using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>The outcome of inserting PDF service tasks into <c>process.bpmn</c>.</summary>
internal sealed record PdfProcessRewriteResult(
    ValueList<string> InsertedTasks,
    ValueList<string> SkippedTasks,
    ValueList<Finding> Findings
);

/// <summary>
/// Splices a <c>pdf</c> service task into <see cref="FormsProcessDocument"/> after each task that previously relied on
/// <c>enablePdfCreation</c>, respecting <c>gatewayAction</c> gateways, pinning <c>connectedDataTypeId</c> on downstream
/// conditional gateways, and updating BPMN diagram shapes and edges.
/// </summary>
internal static class PdfProcessPlanner
{
    public const string PdfTaskPrefix = "PdfTask_";
    private const string PdfTaskName = "Lag PDF";
    private const string PdfGuide = "https://docs.altinn.studio/nb/altinn-studio/v8/guides/development/pdf";

    public static string PdfTaskIdFor(string taskId) => PdfTaskPrefix + taskId;

    private static string PdfFlowId(string pdfTaskId, string target) => $"Flow_{pdfTaskId}_to_{target}";

    public static bool HasPdfServiceTaskFor(FormsProcessDocument document, string taskId)
    {
        var pdfTaskId = PdfTaskIdFor(taskId);
        var v9 = new V9ProcessParser(document);
        foreach (var task in document.Tasks)
        {
            if (
                v9.TryParse(task, out var parsed, out _)
                && parsed.Element == ProcessTaskElement.ServiceTask
                && parsed.Id == pdfTaskId
                && parsed.TaskType == "pdf"
            )
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The source tasks of custom PDFs matching the service task and flow this planner inserts. A matching folder name
    /// alone cannot tell us that a PDF was migrated.
    /// </summary>
    public static ValueList<string> CustomPdfSources(FormsProcessDocument document)
    {
        var graph = new V9ProcessGraph(document);
        var sources = new List<string>();
        foreach (var task in graph.Tasks)
        {
            var pdf = task.Value;
            if (
                pdf.Element != ProcessTaskElement.ServiceTask
                || pdf.TaskType != "pdf"
                || pdf.HasAutoPdfTaskIds
                || !pdf.Id.StartsWith(PdfTaskPrefix, StringComparison.Ordinal)
            )
            {
                continue;
            }

            var sourceTaskId = pdf.Id[PdfTaskPrefix.Length..];
            if (
                sourceTaskId.Length > 0
                && graph.ElementsWithId(sourceTaskId) is [var sourceElement, ..]
                && sourceElement.LocalName == "task"
                && graph.OutgoingFlows(pdf.Id) is [var flow]
                && flow.Value.Id == PdfFlowId(pdf.Id, flow.Value.Target)
            )
            {
                sources.Add(sourceTaskId);
            }
        }

        return [.. sources];
    }

    public static PdfProcessRewriteResult InsertPdfServiceTasks(
        OpenFile<FormsProcessDocument> processFile,
        IReadOnlyList<(string TaskId, string? DataTypeId)> tasks,
        IReadOnlySet<string> tasksWithOwnUiFolder
    )
    {
        if (tasks.Count == 0)
            return new([], [], []);

        var doc = processFile.Document;
        var graph = new V9ProcessGraph(doc);
        var writer = new V9ProcessWriter(processFile.Edit);

        var insertedTasks = new List<string>();
        var skippedTasks = new List<string>();
        var findings = new List<Finding>();
        var insertedIds = new HashSet<string>(StringComparer.Ordinal);
        var pinnedGateways = new HashSet<string>(StringComparer.Ordinal);
        var addedShapes = false;

        foreach (var (taskId, dataTypeId) in tasks)
        {
            var hasOwnUiFolder = tasksWithOwnUiFolder.Contains(taskId);
            var matching = graph.ElementsWithId(taskId);
            if (matching.Count != 1)
            {
                var count = matching.Count;
                findings.Add(
                    Finding.Warning(
                        "pdf.sourceCount",
                        count == 0
                            ? $"Task '{taskId}' was not found in the process file. Skipped PDF service task insertion."
                            : $"The id '{taskId}' occurs {count} times in the process file. Skipped PDF "
                                + "service task insertion - please make the ids unique and add a 'pdf' service task "
                                + "manually.",
                        [new Evidence(processFile.Path, 0, taskId)]
                    )
                );
                skippedTasks.Add(taskId);
                continue;
            }

            var sourceElement = matching[0];
            if (sourceElement.LocalName != "task")
            {
                findings.Add(
                    Finding.Warning(
                        "pdf.invalidSource",
                        $"The id '{taskId}' in applicationmetadata.json refers to a <{sourceElement.LocalName}>, not a task, "
                            + "in the process file. Skipped PDF service task insertion - please verify the taskId and add "
                            + "a 'pdf' service task manually.",
                        [new Evidence(processFile.Path, sourceElement.Range.Start.Line, taskId)]
                    )
                );
                skippedTasks.Add(taskId);
                continue;
            }

            var outgoing = graph.OutgoingFlows(taskId);
            if (outgoing.Count != 1)
            {
                findings.Add(
                    Finding.Warning(
                        "pdf.outgoingFlows",
                        $"Task '{taskId}' has {outgoing.Count} outgoing sequence flows (expected exactly 1). "
                            + "Skipped automatic PDF service task insertion - please add a 'pdf' service task manually.",
                        [new Evidence(processFile.Path, sourceElement.Range.Start.Line, taskId)]
                    )
                );
                skippedTasks.Add(taskId);
                continue;
            }

            var taskFlow = outgoing[0];
            var pdfTaskId = PdfTaskIdFor(taskId);

            if (graph.ContainsElementId(pdfTaskId) || insertedIds.Contains(pdfTaskId))
            {
                if (
                    graph.TryGetTask(pdfTaskId, out var existingTask)
                    && existingTask.Value.Element == ProcessTaskElement.ServiceTask
                    && existingTask.Value.TaskType == "pdf"
                )
                {
                    findings.Add(
                        Finding.Warning(
                            "pdf.alreadyPresent",
                            $"An element with id '{pdfTaskId}' already exists; treating task '{taskId}' as already migrated.",
                            [new Evidence(processFile.Path, existingTask.Entry.Range.Start.Line, pdfTaskId)]
                        )
                    );
                    continue;
                }

                findings.Add(
                    Finding.Warning(
                        "pdf.taskIdCollision",
                        $"An element with id '{pdfTaskId}' already exists but is not a PDF service task. Skipped PDF "
                            + "service task insertion - please resolve the id collision and add a 'pdf' service task manually.",
                        [new Evidence(processFile.Path, 0, pdfTaskId)]
                    )
                );
                skippedTasks.Add(taskId);
                continue;
            }

            var flow = taskFlow;
            var taskType = graph.TryGetTask(taskId, out var parsedTask) ? parsedTask.Value.TaskType : null;
            var routing = FindGatewayActionRouting(taskType, taskFlow, graph);
            switch (routing)
            {
                case GatewayActionRouting.SignBranch signBranch:
                    flow = signBranch.SignFlow;
                    break;
                case GatewayActionRouting.Unsupported unsupported:
                    var mode = hasOwnUiFolder
                        ? $"with the layout set Altinn Studio uses for a custom PDF ({PdfGuide}), not autoPdfTaskIds,"
                        : $"with autoPdfTaskIds '{taskId}'";
                    findings.Add(
                        Finding.Warning(
                            "pdf.chooseGatewayBranch",
                            $"Gateway '{unsupported.GatewayId}' after task '{taskId}' routes on gatewayAction, which a PDF "
                                + "service task between them would replace with its own action. Skipped PDF service task "
                                + $"insertion - add a 'pdf' service task '{pdfTaskId}' {mode} on the "
                                + $"branch of '{unsupported.GatewayId}' that should produce the PDF.",
                            [new Evidence(processFile.Path, 0, unsupported.GatewayId)]
                        )
                    );
                    skippedTasks.Add(taskId);
                    continue;
            }

            if (flow.Value.Id is not { Length: > 0 } flowId)
            {
                skippedTasks.Add(taskId);
                continue;
            }

            var originalTarget = flow.Value.Target;
            var newFlowId = PdfFlowId(pdfTaskId, originalTarget);
            if (graph.ContainsElementId(newFlowId) || insertedIds.Contains(newFlowId))
            {
                findings.Add(
                    Finding.Warning(
                        "pdf.flowIdCollision",
                        $"A sequence flow id '{newFlowId}' already exists. Skipped PDF service task insertion to avoid a "
                            + "duplicate id - please resolve the collision and add a 'pdf' service task manually.",
                        [new Evidence(processFile.Path, 0, newFlowId)]
                    )
                );
                skippedTasks.Add(taskId);
                continue;
            }

            if (routing is GatewayActionRouting.SignBranch { GatewayId: var signGatewayId })
            {
                findings.Add(
                    Finding.Info(
                        "pdf.signBranch",
                        $"Put PDF service task '{pdfTaskId}' on the sign branch of gateway '{signGatewayId}', which "
                            + $"routes on gatewayAction after signing task '{taskId}'. As in v8, signing makes the PDF and "
                            + "rejecting does not.",
                        [new Evidence(processFile.Path, 0, signGatewayId), new Evidence(processFile.Path, 0, pdfTaskId)]
                    )
                );
            }

            var sourceAnchor = graph.ElementsWithId(flow.Value.Source) is [var anchor, ..] ? anchor : sourceElement;

            writer.InsertServiceTask(
                flow.Entry,
                sourceAnchor,
                pdfTaskId,
                PdfTaskName,
                newFlowId,
                new V9ServiceTaskConfig.Pdf(hasOwnUiFolder ? null : taskId)
            );
            insertedIds.Add(pdfTaskId);
            insertedIds.Add(newFlowId);
            insertedTasks.Add(taskId);

            foreach (
                var pin in ServiceTaskGatewayPinning.PinDownstreamGateways(
                    graph,
                    writer,
                    originalTarget,
                    dataTypeId,
                    pinnedGateways
                )
            )
            {
                findings.Add(
                    pin.Pinned
                        ? Finding.Warning(
                            "pdf.pinnedGatewayModel",
                            $"Gateway '{pin.GatewayId}' evaluates expressions and previously inferred its data model "
                                + $"from task '{taskId}', which the inserted PDF service task now precedes. Set "
                                + $"<altinn:connectedDataTypeId>{dataTypeId}</altinn:connectedDataTypeId> on the "
                                + "gateway to preserve that behavior - adjust it if the gateway expressions target "
                                + "a different data model.",
                            [new Evidence(processFile.Path, pin.Line, pin.GatewayId)]
                        )
                        : Finding.Warning(
                            "pdf.unknownGatewayModel",
                            $"Gateway '{pin.GatewayId}' evaluates expressions and previously inferred its data model "
                                + $"from task '{taskId}', which the inserted PDF service task now precedes. The "
                                + "data type could not be determined from applicationmetadata.json - please set "
                                + "<altinn:connectedDataTypeId> on the gateway manually.",
                            [new Evidence(processFile.Path, pin.Line, pin.GatewayId)]
                        )
                );
            }

            if (doc.HasDiagram)
            {
                var flowSourceId = flow.Value.Source;
                if (writer.TryAddDiagramTaskAndEdge(flowSourceId, pdfTaskId, flowId, newFlowId, originalTarget))
                {
                    addedShapes = true;
                }
                else
                {
                    var kindLabel = sourceAnchor.LocalName == "exclusiveGateway" ? "gateway" : "task";
                    findings.Add(
                        Finding.Warning(
                            "pdf.missingShape",
                            $"Could not find a diagram shape for {kindLabel} '{flowSourceId}', so the diagram in process.bpmn is out of "
                                + $"date; skipped adding a shape for '{pdfTaskId}'. The process is valid but the diagram is "
                                + "incomplete - regenerate the layout in Designer.",
                            [new Evidence(processFile.Path, 0, flowSourceId)]
                        )
                    );
                }
            }
        }

        if (addedShapes)
        {
            findings.Add(
                Finding.Warning(
                    "pdf.reviewDiagram",
                    "The process has a BPMN diagram. Diagram shapes for the inserted PDF service task(s) were "
                        + "added below the task or gateway each follows, with best-effort placement - open the process "
                        + "in Altinn Studio Designer to auto-arrange the layout if desired.",
                    [.. insertedTasks.Select(id => new Evidence(processFile.Path, 0, PdfTaskIdFor(id)))]
                )
            );
        }

        var orderedFindings = findings
            .OrderBy(f => f.Kind is FindingKind.Warning or FindingKind.Manual or FindingKind.Failed)
            .ToArray();
        return new([.. insertedTasks], [.. skippedTasks], [.. orderedFindings]);
    }

    private abstract record GatewayActionRouting
    {
        public sealed record None : GatewayActionRouting;

        public sealed record SignBranch(string GatewayId, V9ProcessGraph.Flow SignFlow) : GatewayActionRouting;

        public sealed record Unsupported(string GatewayId) : GatewayActionRouting;
    }

    private static GatewayActionRouting FindGatewayActionRouting(
        string? taskType,
        V9ProcessGraph.Flow taskFlow,
        V9ProcessGraph graph
    )
    {
        var targetId = taskFlow.Value.Target;
        if (FindGatewayActionGateway(targetId, graph) is not { } gateway)
            return new GatewayActionRouting.None();

        var gatewayId = gateway.Id;
        var flows = graph.OutgoingFlows(gatewayId);
        var signFlow = flows.FirstOrDefault(flow => HasActionCondition(flow.Value, "sign"));
        if (
            gatewayId == targetId
            && taskType == "signing"
            && gateway.DefaultFlowId is null
            && graph.IncomingFlows(gatewayId).Count == 1
            && flows.Count == 2
            && signFlow is not null
            && flows.Any(flow => !ReferenceEquals(flow, signFlow) && HasActionCondition(flow.Value, "reject"))
            && FindGatewayActionGateway(signFlow.Value.Target, graph) is null
        )
        {
            return new GatewayActionRouting.SignBranch(gatewayId, signFlow);
        }

        return new GatewayActionRouting.Unsupported(gatewayId);
    }

    private static V9ExclusiveGateway? FindGatewayActionGateway(string elementId, V9ProcessGraph graph)
    {
        foreach (var gateway in graph.ReachableExclusiveGateways(elementId))
        {
            if (
                graph
                    .OutgoingFlows(gateway.Value.Id)
                    .Any(flow => flow.Value.ConditionExpression is { } condition && ReferencesGatewayAction(condition))
            )
            {
                return gateway.Value;
            }
        }

        return null;
    }

    private static bool HasActionCondition(V9SequenceFlow flow, string action) =>
        flow.ConditionExpression is { } condition
        && FormsExpression.TryParse(condition, out var expr)
        && expr
            is FormsExpression.FunctionCall
            {
                Function: "equals",
                Arguments: [
                    FormsExpression.FunctionCall { Function: "gatewayAction", Arguments.Count: 0 },
                    FormsExpression.Text { Value: var value },
                ],
            }
        && value == action;

    private static bool ReferencesGatewayAction(string condition) =>
        FormsExpression.TryParse(condition, out var expr)
            ? ReadsGatewayAction(expr)
            : condition.Contains("gatewayAction", StringComparison.Ordinal);

    private static bool ReadsGatewayAction(FormsExpression expression) =>
        expression is FormsExpression.FunctionCall call
        && (call.Function == "gatewayAction" || call.Arguments.Any(ReadsGatewayAction));
}
