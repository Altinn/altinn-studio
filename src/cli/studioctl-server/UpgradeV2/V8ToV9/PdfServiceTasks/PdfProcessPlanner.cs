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
        var v9 = new V9ProcessParser(document);
        var taskElementsById = new Dictionary<string, ProcessElementEntry>(StringComparer.Ordinal);
        foreach (var element in document.Elements)
        {
            if (element.Id is { Length: > 0 } id && !taskElementsById.ContainsKey(id))
                taskElementsById.Add(id, element);
        }

        var outgoingBySource = BuildOutgoingFlows(document, v9);
        var sources = new List<string>();
        foreach (var entry in document.Tasks)
        {
            if (
                !v9.TryParse(entry, out var pdf, out _)
                || pdf.Element != ProcessTaskElement.ServiceTask
                || pdf.TaskType != "pdf"
                || pdf.HasAutoPdfTaskIds
                || !pdf.Id.StartsWith(PdfTaskPrefix, StringComparison.Ordinal)
            )
            {
                continue;
            }

            var sourceTaskId = pdf.Id[PdfTaskPrefix.Length..];
            if (
                taskElementsById.TryGetValue(sourceTaskId, out var sourceElement)
                && sourceElement.LocalName == "task"
                && outgoingBySource.TryGetValue(pdf.Id, out var outgoing)
                && outgoing is [var flow]
                && flow.Parsed.Id == PdfFlowId(pdf.Id, flow.Parsed.Target)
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
        var v9 = new V9ProcessParser(doc);
        var writer = new V9ProcessWriter(processFile.Edit);

        var elementsById = doc
            .Elements.Where(e => e.Id is not null)
            .GroupBy(e => e.Id ?? string.Empty, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        var parsedTasksById = new Dictionary<string, (ProcessTaskEntry Entry, V9ProcessTask Parsed)>(
            StringComparer.Ordinal
        );
        foreach (var task in doc.Tasks)
        {
            if (v9.TryParse(task, out var parsed, out _) && !parsedTasksById.ContainsKey(parsed.Id))
                parsedTasksById.Add(parsed.Id, (task, parsed));
        }

        var gatewaysById = new Dictionary<string, (ExclusiveGatewayEntry Entry, V9ExclusiveGateway Parsed)>(
            StringComparer.Ordinal
        );
        foreach (var gateway in doc.ExclusiveGateways)
        {
            if (v9.TryParse(gateway, out var parsed, out _) && !gatewaysById.ContainsKey(parsed.Id))
                gatewaysById.Add(parsed.Id, (gateway, parsed));
        }

        var outgoingBySource = BuildOutgoingFlows(doc, v9);
        var incomingByTarget = BuildIncomingFlows(doc, v9);

        var insertedTasks = new List<string>();
        var skippedTasks = new List<string>();
        var findings = new List<Finding>();
        var insertedIds = new HashSet<string>(StringComparer.Ordinal);
        var pinnedGateways = new HashSet<string>(StringComparer.Ordinal);
        var addedShapes = false;

        foreach (var (taskId, dataTypeId) in tasks)
        {
            var hasOwnUiFolder = tasksWithOwnUiFolder.Contains(taskId);
            if (!elementsById.TryGetValue(taskId, out var matching) || matching.Count != 1)
            {
                var count = matching?.Count ?? 0;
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

            var outgoing = outgoingBySource.TryGetValue(taskId, out var list) ? list : [];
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

            if (elementsById.ContainsKey(pdfTaskId) || insertedIds.Contains(pdfTaskId))
            {
                if (
                    parsedTasksById.TryGetValue(pdfTaskId, out var existingTask)
                    && existingTask.Parsed.Element == ProcessTaskElement.ServiceTask
                    && existingTask.Parsed.TaskType == "pdf"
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
            var taskType = parsedTasksById.TryGetValue(taskId, out var parsedTask) ? parsedTask.Parsed.TaskType : null;
            var routing = FindGatewayActionRouting(
                taskType,
                taskFlow,
                gatewaysById,
                outgoingBySource,
                incomingByTarget
            );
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

            if (flow.Parsed.Id is not { Length: > 0 } flowId)
            {
                skippedTasks.Add(taskId);
                continue;
            }

            var originalTarget = flow.Parsed.Target;
            var newFlowId = PdfFlowId(pdfTaskId, originalTarget);
            if (elementsById.ContainsKey(newFlowId) || insertedIds.Contains(newFlowId))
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

            var sourceAnchor =
                elementsById.TryGetValue(flow.Parsed.Source, out var anchors) && anchors.Count > 0
                    ? anchors[0]
                    : sourceElement;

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

            EnsureGatewayDataTypes(
                processFile.Path,
                writer,
                originalTarget,
                taskId,
                dataTypeId,
                gatewaysById,
                outgoingBySource,
                pinnedGateways,
                visited: [],
                findings
            );

            if (doc.HasDiagram)
            {
                var flowSourceId = flow.Parsed.Source;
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

    private sealed record FlowInfo(SequenceFlowEntry Entry, V9SequenceFlow Parsed);

    private abstract record GatewayActionRouting
    {
        public sealed record None : GatewayActionRouting;

        public sealed record SignBranch(string GatewayId, FlowInfo SignFlow) : GatewayActionRouting;

        public sealed record Unsupported(string GatewayId) : GatewayActionRouting;
    }

    private static Dictionary<string, List<FlowInfo>> BuildOutgoingFlows(
        FormsProcessDocument document,
        V9ProcessParser parser
    )
    {
        var map = new Dictionary<string, List<FlowInfo>>(StringComparer.Ordinal);
        foreach (var entry in document.SequenceFlows)
        {
            if (!parser.TryParse(entry, out var parsed, out _))
                continue;
            if (!map.TryGetValue(parsed.Source, out var list))
            {
                list = [];
                map.Add(parsed.Source, list);
            }

            list.Add(new FlowInfo(entry, parsed));
        }

        return map;
    }

    private static Dictionary<string, List<FlowInfo>> BuildIncomingFlows(
        FormsProcessDocument document,
        V9ProcessParser parser
    )
    {
        var map = new Dictionary<string, List<FlowInfo>>(StringComparer.Ordinal);
        foreach (var entry in document.SequenceFlows)
        {
            if (!parser.TryParse(entry, out var parsed, out _))
                continue;
            if (!map.TryGetValue(parsed.Target, out var list))
            {
                list = [];
                map.Add(parsed.Target, list);
            }

            list.Add(new FlowInfo(entry, parsed));
        }

        return map;
    }

    private static GatewayActionRouting FindGatewayActionRouting(
        string? taskType,
        FlowInfo taskFlow,
        Dictionary<string, (ExclusiveGatewayEntry Entry, V9ExclusiveGateway Parsed)> gatewaysById,
        Dictionary<string, List<FlowInfo>> outgoingBySource,
        Dictionary<string, List<FlowInfo>> incomingByTarget
    )
    {
        var targetId = taskFlow.Parsed.Target;
        if (FindGatewayActionGateway(targetId, gatewaysById, outgoingBySource, visited: []) is not { } gateway)
            return new GatewayActionRouting.None();

        var gatewayId = gateway.Id;
        if (
            gatewayId == targetId
            && taskType == "signing"
            && gateway.DefaultFlowId is null
            && incomingByTarget.TryGetValue(gatewayId, out var incoming)
            && incoming.Count == 1
            && outgoingBySource.TryGetValue(gatewayId, out var flows)
            && flows.Count == 2
            && flows.Find(flow => HasActionCondition(flow.Parsed, "sign")) is { } signFlow
            && flows.Exists(flow => !ReferenceEquals(flow, signFlow) && HasActionCondition(flow.Parsed, "reject"))
            && FindGatewayActionGateway(signFlow.Parsed.Target, gatewaysById, outgoingBySource, visited: []) is null
        )
        {
            return new GatewayActionRouting.SignBranch(gatewayId, signFlow);
        }

        return new GatewayActionRouting.Unsupported(gatewayId);
    }

    private static V9ExclusiveGateway? FindGatewayActionGateway(
        string elementId,
        Dictionary<string, (ExclusiveGatewayEntry Entry, V9ExclusiveGateway Parsed)> gatewaysById,
        Dictionary<string, List<FlowInfo>> outgoingBySource,
        HashSet<string> visited
    )
    {
        if (!gatewaysById.TryGetValue(elementId, out var gateway) || !visited.Add(elementId))
            return null;

        if (!outgoingBySource.TryGetValue(elementId, out var outgoing))
            return null;

        if (
            outgoing.Exists(flow =>
                flow.Parsed.ConditionExpression is { } condition && ReferencesGatewayAction(condition)
            )
        )
            return gateway.Parsed;

        foreach (var flow in outgoing)
        {
            if (FindGatewayActionGateway(flow.Parsed.Target, gatewaysById, outgoingBySource, visited) is { } downstream)
                return downstream;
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

    private static void EnsureGatewayDataTypes(
        AppPath processPath,
        V9ProcessWriter writer,
        string elementId,
        string sourceTaskId,
        string? dataTypeId,
        Dictionary<string, (ExclusiveGatewayEntry Entry, V9ExclusiveGateway Parsed)> gatewaysById,
        Dictionary<string, List<FlowInfo>> outgoingBySource,
        HashSet<string> pinnedGateways,
        HashSet<string> visited,
        List<Finding> findings
    )
    {
        if (!gatewaysById.TryGetValue(elementId, out var gateway) || !visited.Add(elementId))
            return;

        var outgoing = outgoingBySource.TryGetValue(elementId, out var list) ? list : [];
        var hasConditions = outgoing.Exists(f => f.Parsed.ConditionExpression is not null);
        if (hasConditions && gateway.Parsed.ConnectedDataTypeId is null && pinnedGateways.Add(elementId))
        {
            if (dataTypeId is null)
            {
                findings.Add(
                    Finding.Warning(
                        "pdf.unknownGatewayModel",
                        $"Gateway '{elementId}' evaluates expressions and previously inferred its data model "
                            + $"from task '{sourceTaskId}', which the inserted PDF service task now precedes. The "
                            + "data type could not be determined from applicationmetadata.json - please set "
                            + "<altinn:connectedDataTypeId> on the gateway manually.",
                        [new Evidence(processPath, gateway.Entry.Range.Start.Line, elementId)]
                    )
                );
            }
            else
            {
                writer.SetGatewayConnectedDataType(gateway.Entry, dataTypeId);
                findings.Add(
                    Finding.Warning(
                        "pdf.pinnedGatewayModel",
                        $"Gateway '{elementId}' evaluates expressions and previously inferred its data model "
                            + $"from task '{sourceTaskId}', which the inserted PDF service task now precedes. Set "
                            + $"<altinn:connectedDataTypeId>{dataTypeId}</altinn:connectedDataTypeId> on the "
                            + "gateway to preserve that behavior - adjust it if the gateway expressions target "
                            + "a different data model.",
                        [new Evidence(processPath, gateway.Entry.Range.Start.Line, elementId)]
                    )
                );
            }
        }

        foreach (var flow in outgoing)
        {
            EnsureGatewayDataTypes(
                processPath,
                writer,
                flow.Parsed.Target,
                sourceTaskId,
                dataTypeId,
                gatewaysById,
                outgoingBySource,
                pinnedGateways,
                visited,
                findings
            );
        }
    }
}
