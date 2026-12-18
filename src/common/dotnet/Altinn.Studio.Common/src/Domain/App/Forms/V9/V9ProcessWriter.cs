using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Writes what v9 of the app library reads in a process file, into an <see cref="AppFileEdit"/>. Everything it does
/// not change stays as written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V9ProcessWriter
{
    private const string BpmnPrefix = "bpmn";
    private const string AltinnPrefix = "altinn";
    private const string BpmnDiPrefix = "bpmndi";
    private const string DcPrefix = "dc";
    private const string DiPrefix = "di";
    private const int ShapeWidth = 100;
    private const int ShapeHeight = 80;
    private const int ShapeVerticalGap = 60;

    private readonly AppFileEdit _edit;
    private readonly HashSet<XmlSourceElement> _renamedListings = [];

    /// <summary>A writer into the changes of one document.</summary>
    public V9ProcessWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
    }

    /// <summary>Gives a task its type, with the elements that hold it when the task has none.</summary>
    public void SetTaskType(ProcessTaskEntry task, string taskType)
    {
        SerializationCompat.ThrowIfNull(taskType, nameof(taskType));
        Own(task);
        ProcessTaskWriting.SetExtension(_edit.Xml, task, ProcessTaskParsing.TaskExtensionElement(task), taskType, []);
    }

    /// <summary>Writes a task as the element given. Its id, its attributes and what it holds stay as they are.</summary>
    public void SetElement(ProcessTaskEntry task, ProcessTaskElement element)
    {
        Own(task);
        if (task.Element != element)
        {
            _edit.Xml.Rename(task.Node, element == ProcessTaskElement.ServiceTask ? "serviceTask" : "task");
        }
    }

    /// <summary>
    /// Gives a <c>subformPdf</c> task its <c>subformUiFolder</c>, adding <c>subformPdfConfig</c> and its enclosing
    /// extension elements when the task has none.
    /// </summary>
    public void SetSubformUiFolder(ProcessTaskEntry task, string uiFolder)
    {
        SerializationCompat.ThrowIfNull(uiFolder, nameof(uiFolder));
        Own(task);
        if (
            !ProcessTaskParsing.TryFindExtensionChild(
                task,
                ProcessTaskParsing.SubformPdfConfig,
                out XmlSourceElement? config,
                out _
            )
        )
        {
            throw new InvalidOperationException("subformPdfConfig is written more than once.");
        }

        var folder = new XmlNewElement(
            FormsProcess.AltinnNamespace,
            ProcessTaskParsing.SubformUiFolder,
            AltinnPrefix,
            uiFolder
        );
        if (config is not null)
        {
            if (!ProcessTaskParsing.TryFindChild(config, ProcessTaskParsing.SubformUiFolder, out var existing, out _))
                throw new InvalidOperationException("subformUiFolder is written more than once.");
            if (existing is not null)
                _edit.Xml.SetText(existing, uiFolder);
            else
                _edit.Xml.Append(config, folder);
            return;
        }
        var addedConfig = new XmlNewElement(
            FormsProcess.AltinnNamespace,
            ProcessTaskParsing.SubformPdfConfig,
            AltinnPrefix
        ).With(folder);
        ProcessTaskWriting.Append(_edit.Xml, task, ProcessTaskParsing.TaskExtensionElement(task), [addedConfig]);
    }

    /// <summary>
    /// Names the data type a task keeps its signatures in, in place of the one its <c>signatureConfig</c> names.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The task has no one <c>signatureConfig</c> that names one signature data type.
    /// </exception>
    public void SetSignatureDataType(ProcessTaskEntry task, string dataTypeId)
    {
        SerializationCompat.ThrowIfNull(dataTypeId, nameof(dataTypeId));
        XmlSourceElement config = SignatureConfig(task);
        if (
            !ProcessTaskParsing.TryFindChild(config, ProcessTaskParsing.SignatureDataType, out var written, out _)
            || written is null
        )
        {
            throw new InvalidOperationException("signatureConfig does not name one signature data type.");
        }

        _edit.Xml.SetText(written, dataTypeId);
    }

    /// <summary>
    /// Makes the signing validator run in a task, in place of what its <c>signatureConfig</c> says of that, if
    /// anything.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The task has no one <c>signatureConfig</c>, or it says more than once whether the validator runs.
    /// </exception>
    public void SetRunDefaultValidator(ProcessTaskEntry task)
    {
        XmlSourceElement config = SignatureConfig(task);
        if (!ProcessTaskParsing.TryFindChild(config, ProcessTaskParsing.RunDefaultValidator, out var written, out _))
        {
            throw new InvalidOperationException("runDefaultValidator is written more than once.");
        }

        if (written is not null)
        {
            _edit.Xml.SetText(written, "true");
        }
        else
        {
            _edit.Xml.Append(
                config,
                new XmlNewElement(
                    FormsProcess.AltinnNamespace,
                    ProcessTaskParsing.RunDefaultValidator,
                    AltinnPrefix,
                    "true"
                )
            );
        }
    }

    private XmlSourceElement SignatureConfig(ProcessTaskEntry task)
    {
        Own(task);
        if (
            !ProcessTaskParsing.TryFindExtensionChild(
                task,
                ProcessTaskParsing.SignatureConfig,
                out XmlSourceElement? config,
                out _
            ) || config is null
        )
        {
            throw new InvalidOperationException("The task has no one signatureConfig.");
        }

        return config;
    }

    /// <summary>
    /// Splices a service task onto <paramref name="flow"/>: redirects <paramref name="flow"/> to
    /// <paramref name="taskId"/>, inserts the service task after <paramref name="sourceAnchor"/>, inserts
    /// <paramref name="newFlowId"/> from <paramref name="taskId"/> to the original target, and updates the original
    /// target's <c>incoming</c> hint when it matches <paramref name="flow"/>.
    /// </summary>
    public void InsertServiceTask(
        SequenceFlowEntry flow,
        ProcessElementEntry sourceAnchor,
        string taskId,
        string taskName,
        string newFlowId,
        V9ServiceTaskConfig config
    )
    {
        SerializationCompat.ThrowIfNull(flow, nameof(flow));
        SerializationCompat.ThrowIfNull(sourceAnchor, nameof(sourceAnchor));
        SerializationCompat.ThrowIfNull(taskId, nameof(taskId));
        SerializationCompat.ThrowIfNull(taskName, nameof(taskName));
        SerializationCompat.ThrowIfNull(newFlowId, nameof(newFlowId));
        SerializationCompat.ThrowIfNull(config, nameof(config));
        if (!ReferenceEquals(flow.Document, _edit.Document) || !ReferenceEquals(sourceAnchor.Document, _edit.Document))
        {
            throw new ArgumentException("The element is not from the document being changed.", nameof(flow));
        }

        XmlSourceAttribute targetRef =
            flow.Node.Attribute(string.Empty, "targetRef")
            ?? throw new InvalidOperationException("The sequence flow has no targetRef.");
        string flowId =
            flow.Node.Attribute(string.Empty, "id")?.Value
            ?? throw new InvalidOperationException("The sequence flow has no id.");
        string originalTarget = targetRef.Value;
        string bpmnNs = flow.Node.NamespaceUri.Length > 0 ? flow.Node.NamespaceUri : FormsProcess.BpmnNamespace;

        _edit.Xml.SetValue(targetRef, taskId);

        XmlNewElement taskExtension = BuildTaskExtension(config);

        var serviceTask = new XmlNewElement(bpmnNs, "serviceTask", BpmnPrefix)
            .With("id", taskId)
            .With("name", taskName)
            .With(new XmlNewElement(bpmnNs, ProcessTaskParsing.ExtensionElements, BpmnPrefix).With(taskExtension))
            .With(new XmlNewElement(bpmnNs, "incoming", BpmnPrefix, flowId))
            .With(new XmlNewElement(bpmnNs, "outgoing", BpmnPrefix, newFlowId));

        var newFlow = new XmlNewElement(bpmnNs, SequenceFlowEntry.Element, BpmnPrefix)
            .With("id", newFlowId)
            .With("sourceRef", taskId)
            .With("targetRef", originalTarget);

        _edit.Xml.InsertAfter(sourceAnchor.Node, serviceTask);
        _edit.Xml.InsertAfter(flow.Node, newFlow);

        if (flow.Document.ProcessElement is { } process)
        {
            foreach (XmlSourceElement element in process.Children)
            {
                if (element.Attribute(string.Empty, "id")?.Value != originalTarget)
                {
                    continue;
                }

                foreach (XmlSourceElement child in element.Children)
                {
                    if (child.LocalName == "incoming" && child.Text == flowId)
                    {
                        _edit.Xml.SetText(child, newFlowId);
                        break;
                    }
                }

                break;
            }
        }
    }

    /// <summary>
    /// Leads <paramref name="flow"/> to where the last of <paramref name="past"/> leads, which are the flows an instance
    /// took from the old target of <paramref name="flow"/> to there. Joins their edges in the diagram. What is between
    /// them stays in the process until it is given to <see cref="Remove"/>.
    /// </summary>
    public void LeadPast(SequenceFlowEntry flow, ValueList<SequenceFlowEntry> past)
    {
        SerializationCompat.ThrowIfNull(flow, nameof(flow));
        if (past.Count == 0)
        {
            throw new ArgumentException("There is nothing to lead past.", nameof(past));
        }

        Own(flow.Document);
        foreach (SequenceFlowEntry entry in past)
        {
            Own(entry.Document);
        }

        SequenceFlowEntry last = past[past.Count - 1];
        string flowId = Required(flow.Node, "id").Value;
        string lastId = Required(last.Node, "id").Value;
        string target = Required(last.Node, "targetRef").Value;
        _edit.Xml.SetValue(Required(flow.Node, "targetRef"), target);
        foreach (XmlSourceElement listing in Listings(flow.Document, target, "incoming", lastId))
        {
            _edit.Xml.SetText(listing, flowId);
            _renamedListings.Add(listing);
        }

        JoinEdges(flow.Document, flowId, [.. past.Select(entry => Required(entry.Node, "id").Value)]);
    }

    /// <summary>
    /// Removes elements of the process, with their shapes and edges in the diagram. A flow among them is also taken out
    /// of what the elements it joined list as <c>incoming</c> and <c>outgoing</c>.
    /// </summary>
    public void Remove(ValueList<ProcessElementEntry> elements)
    {
        var ids = new HashSet<string>(elements.Select(element => element.Id).OfType<string>(), StringComparer.Ordinal);
        foreach (ProcessElementEntry element in elements)
        {
            Own(element.Document);
            _edit.Xml.Remove(element.Node);
            if (element.Id is not { } id)
            {
                continue;
            }

            foreach ((string end, string direction) in new[] { ("sourceRef", "outgoing"), ("targetRef", "incoming") })
            {
                if (
                    element.Node.Attribute(string.Empty, end)?.Value is not { } joined
                    || element.LocalName != SequenceFlowEntry.Element
                    || ids.Contains(joined)
                )
                {
                    continue;
                }

                foreach (XmlSourceElement listing in Listings(element.Document, joined, direction, id))
                {
                    if (!_renamedListings.Contains(listing))
                    {
                        _edit.Xml.Remove(listing);
                    }
                }
            }

            foreach (XmlSourceElement drawn in element.Document.DiagramPlane?.Children ?? [])
            {
                if (drawn.Attribute(string.Empty, "bpmnElement")?.Value == id)
                {
                    _edit.Xml.Remove(drawn);
                }
            }
        }
    }

    // The waypoints of the flow up to the first element between, and then those of the flows past it, which each start
    // where the one before ends. A diagram that does not draw all of them is left for the person who opens it.
    private void JoinEdges(FormsProcessDocument document, string flowId, ValueList<string> past)
    {
        if (document.DiagramPlane is not { } plane || Waypoints(plane, flowId) is not { Count: >= 2 } own)
        {
            return;
        }

        var joined = new List<XmlSourceElement>();
        foreach (string id in past)
        {
            List<XmlSourceElement> next = Waypoints(plane, id);
            if (next.Count < 2)
            {
                return;
            }

            if (joined.Count > 0)
            {
                joined.RemoveAt(joined.Count - 1);
            }

            joined.AddRange(next.Skip(1));
        }

        XmlSourceElement end = own[own.Count - 1];
        _edit.Xml.SetValue(Required(end, "x"), Required(joined[0], "x").Value);
        _edit.Xml.SetValue(Required(end, "y"), Required(joined[0], "y").Value);
        foreach (XmlSourceElement waypoint in joined.Skip(1))
        {
            _edit.Xml.InsertAfter(
                end,
                new XmlNewElement(FormsProcess.DiagramNamespace, "waypoint", DiPrefix)
                    .With("x", Required(waypoint, "x").Value)
                    .With("y", Required(waypoint, "y").Value)
            );
        }
    }

    // None when one of them has no place.
    private static List<XmlSourceElement> Waypoints(XmlSourceElement plane, string flowId)
    {
        var waypoints = new List<XmlSourceElement>();
        foreach (XmlSourceElement child in FindDiagramElement(plane, "BPMNEdge", flowId)?.Children ?? [])
        {
            if (child.LocalName != "waypoint")
            {
                continue;
            }

            if (child.Attribute(string.Empty, "x") is null || child.Attribute(string.Empty, "y") is null)
            {
                return [];
            }

            waypoints.Add(child);
        }

        return waypoints;
    }

    private static List<XmlSourceElement> Listings(
        FormsProcessDocument document,
        string elementId,
        string direction,
        string flowId
    ) =>
        (document.ProcessElement?.Children ?? [])
            .Where(element => element.Attribute(string.Empty, "id")?.Value == elementId)
            .SelectMany(element => element.Children)
            .Where(child => child.LocalName == direction && child.Text.Trim() == flowId)
            .ToList();

    private static XmlSourceAttribute Required(XmlSourceElement element, string name) =>
        element.Attribute(string.Empty, name)
        ?? throw new InvalidOperationException($"The {element.LocalName} has no {name}.");

    internal static XmlNewElement BuildTaskExtension(V9ServiceTaskConfig config)
    {
        switch (config)
        {
            case V9ServiceTaskConfig.Pdf pdf:
                var pdfExtension = new XmlNewElement(
                    FormsProcess.AltinnNamespace,
                    ProcessTaskParsing.TaskExtension,
                    AltinnPrefix
                ).With(
                    new XmlNewElement(FormsProcess.AltinnNamespace, ProcessTaskParsing.TaskType, AltinnPrefix, "pdf")
                );

                if (pdf.AutoPdfTaskId is not null)
                {
                    pdfExtension.With(
                        new XmlNewElement(FormsProcess.AltinnNamespace, "pdfConfig", AltinnPrefix).With(
                            new XmlNewElement(FormsProcess.AltinnNamespace, "autoPdfTaskIds", AltinnPrefix).With(
                                new XmlNewElement(
                                    FormsProcess.AltinnNamespace,
                                    "taskId",
                                    AltinnPrefix,
                                    pdf.AutoPdfTaskId
                                )
                            )
                        )
                    );
                }

                return pdfExtension;

            case V9ServiceTaskConfig.EFormidling eformidling:
                V9EFormidlingConfig cfg = eformidling.Configuration;
                var eFormidlingConfig = new XmlNewElement(
                    FormsProcess.AltinnNamespace,
                    "eFormidlingConfig",
                    AltinnPrefix
                );

                if (cfg.DisabledEverywhere)
                {
                    eFormidlingConfig.With(
                        new XmlNewElement(FormsProcess.AltinnNamespace, "disabled", AltinnPrefix, "true")
                    );
                }
                else
                {
                    foreach (string env in cfg.DisabledEnvironments)
                    {
                        eFormidlingConfig.With(
                            new XmlNewElement(FormsProcess.AltinnNamespace, "disabled", AltinnPrefix, "true").With(
                                "env",
                                env
                            )
                        );
                    }
                }

                AddIfPresent(eFormidlingConfig, "receiver", cfg.Receiver);
                AddIfPresent(eFormidlingConfig, "process", cfg.Process);
                AddIfPresent(eFormidlingConfig, "standard", cfg.Standard);
                AddIfPresent(eFormidlingConfig, "typeVersion", cfg.TypeVersion);
                AddIfPresent(eFormidlingConfig, "type", cfg.Type);
                AddIfPresent(eFormidlingConfig, "securityLevel", cfg.SecurityLevel);
                AddIfPresent(eFormidlingConfig, "dpfShipmentType", cfg.DpfShipmentType);

                if (cfg.DataTypes.Count > 0)
                {
                    var dataTypes = new XmlNewElement(FormsProcess.AltinnNamespace, "dataTypes", AltinnPrefix);
                    foreach (string dataType in cfg.DataTypes)
                    {
                        dataTypes.With(
                            new XmlNewElement(FormsProcess.AltinnNamespace, "dataType", AltinnPrefix, dataType)
                        );
                    }

                    eFormidlingConfig.With(dataTypes);
                }

                return new XmlNewElement(FormsProcess.AltinnNamespace, ProcessTaskParsing.TaskExtension, AltinnPrefix)
                    .With(
                        new XmlNewElement(
                            FormsProcess.AltinnNamespace,
                            ProcessTaskParsing.TaskType,
                            AltinnPrefix,
                            "eFormidling"
                        )
                    )
                    .With(eFormidlingConfig);

            default:
                throw new ArgumentOutOfRangeException(nameof(config));
        }
    }

    private static void AddIfPresent(XmlNewElement parent, string name, string? value)
    {
        if (value is not null)
        {
            parent.With(new XmlNewElement(FormsProcess.AltinnNamespace, name, AltinnPrefix, value));
        }
    }

    /// <summary>
    /// Sets <c>altinn:connectedDataTypeId</c> on an exclusive gateway, adding <c>bpmn:extensionElements</c> (after any
    /// <c>documentation</c>, or first) and <c>altinn:gatewayExtension</c> when absent.
    /// </summary>
    public void SetGatewayConnectedDataType(ExclusiveGatewayEntry gateway, string dataTypeId)
    {
        SerializationCompat.ThrowIfNull(gateway, nameof(gateway));
        SerializationCompat.ThrowIfNull(dataTypeId, nameof(dataTypeId));
        if (!ReferenceEquals(gateway.Document, _edit.Document))
        {
            throw new ArgumentException("The gateway is not from the document being changed.", nameof(gateway));
        }

        string bpmnNs = gateway.Node.NamespaceUri.Length > 0 ? gateway.Node.NamespaceUri : FormsProcess.BpmnNamespace;
        XmlSourceElement? extensions = null;
        foreach (XmlSourceElement child in gateway.Node.Children)
        {
            if (child.LocalName == ProcessTaskParsing.ExtensionElements)
            {
                extensions = child;
                break;
            }
        }

        XmlSourceElement? gatewayExtension = null;
        if (extensions is not null)
        {
            foreach (XmlSourceElement child in extensions.Children)
            {
                if (child.LocalName == "gatewayExtension")
                {
                    gatewayExtension = child;
                    break;
                }
            }
        }

        if (gatewayExtension is not null)
        {
            foreach (XmlSourceElement child in gatewayExtension.Children)
            {
                if (child.LocalName == "connectedDataTypeId")
                {
                    _edit.Xml.SetText(child, dataTypeId);
                    return;
                }
            }

            _edit.Xml.Append(
                gatewayExtension,
                new XmlNewElement(FormsProcess.AltinnNamespace, "connectedDataTypeId", AltinnPrefix, dataTypeId)
            );
            return;
        }

        var addedGatewayExt = new XmlNewElement(FormsProcess.AltinnNamespace, "gatewayExtension", AltinnPrefix).With(
            new XmlNewElement(FormsProcess.AltinnNamespace, "connectedDataTypeId", AltinnPrefix, dataTypeId)
        );
        if (extensions is not null)
        {
            _edit.Xml.Append(extensions, addedGatewayExt);
            return;
        }

        var addedExtensions = new XmlNewElement(bpmnNs, ProcessTaskParsing.ExtensionElements, BpmnPrefix).With(
            addedGatewayExt
        );
        XmlSourceElement? lastDocumentation = null;
        foreach (XmlSourceElement child in gateway.Node.Children)
        {
            if (child.LocalName == "documentation")
            {
                lastDocumentation = child;
            }
        }

        if (lastDocumentation is not null)
        {
            _edit.Xml.InsertAfter(lastDocumentation, addedExtensions);
        }
        else if (gateway.Node.Children.Count > 0)
        {
            _edit.Xml.InsertBefore(gateway.Node.Children[0], addedExtensions);
        }
        else
        {
            _edit.Xml.Append(gateway.Node, addedExtensions);
        }
    }

    /// <summary>
    /// Adds a BPMN diagram shape below <paramref name="sourceElementId"/> for <paramref name="newTaskId"/>, redirects
    /// the diagram edge for <paramref name="redirectedFlowId"/> to it, and adds an edge for <paramref name="newFlowId"/>
    /// to <paramref name="targetElementId"/>. Returns <c>false</c> when the diagram has no shape with valid bounds for
    /// <paramref name="sourceElementId"/> (or has no diagram plane).
    /// </summary>
    public bool TryAddDiagramTaskAndEdge(
        string sourceElementId,
        string newTaskId,
        string redirectedFlowId,
        string newFlowId,
        string targetElementId
    )
    {
        SerializationCompat.ThrowIfNull(sourceElementId, nameof(sourceElementId));
        SerializationCompat.ThrowIfNull(newTaskId, nameof(newTaskId));
        SerializationCompat.ThrowIfNull(redirectedFlowId, nameof(redirectedFlowId));
        SerializationCompat.ThrowIfNull(newFlowId, nameof(newFlowId));
        SerializationCompat.ThrowIfNull(targetElementId, nameof(targetElementId));
        if (_edit.Document is not FormsProcessDocument document || document.DiagramPlane is not { } plane)
        {
            return false;
        }

        if (
            !TryGetBounds(
                FindDiagramElement(plane, "BPMNShape", sourceElementId),
                out double sx,
                out double sy,
                out double sw,
                out double sh
            )
        )
        {
            return false;
        }

        int taskX = (int)Math.Round(sx + (sw / 2.0) - (ShapeWidth / 2.0));
        int taskY = (int)Math.Round(sy + sh + ShapeVerticalGap);
        int sourceBottomX = (int)Math.Round(sx + (sw / 2.0));
        int sourceBottomY = (int)Math.Round(sy + sh);
        int taskTopX = taskX + (ShapeWidth / 2);
        int taskRightX = taskX + ShapeWidth;
        int taskMidY = taskY + (ShapeHeight / 2);

        int targetX = taskRightX + 80;
        int targetY = taskMidY;
        if (
            TryGetBounds(
                FindDiagramElement(plane, "BPMNShape", targetElementId),
                out double tx,
                out double ty,
                out _,
                out double th
            )
        )
        {
            targetX = (int)Math.Round(tx);
            targetY = (int)Math.Round(ty + (th / 2.0));
        }

        _edit.Xml.Append(
            plane,
            new XmlNewElement(FormsProcess.BpmnDiagramNamespace, "BPMNShape", BpmnDiPrefix)
                .With("id", newTaskId + "_di")
                .With("bpmnElement", newTaskId)
                .With(
                    new XmlNewElement(FormsProcess.DiagramCoordinatesNamespace, "Bounds", DcPrefix)
                        .With("x", taskX.ToString(CultureInfo.InvariantCulture))
                        .With("y", taskY.ToString(CultureInfo.InvariantCulture))
                        .With("width", ShapeWidth.ToString(CultureInfo.InvariantCulture))
                        .With("height", ShapeHeight.ToString(CultureInfo.InvariantCulture))
                )
        );

        if (FindDiagramElement(plane, "BPMNEdge", redirectedFlowId) is { } existingEdge)
        {
            foreach (XmlSourceElement child in existingEdge.Children)
            {
                if (child.LocalName == "waypoint")
                {
                    _edit.Xml.Remove(child);
                }
            }

            _edit.Xml.Append(existingEdge, Waypoint(sourceBottomX, sourceBottomY));
            _edit.Xml.Append(existingEdge, Waypoint(taskTopX, taskY));
        }

        _edit.Xml.Append(
            plane,
            new XmlNewElement(FormsProcess.BpmnDiagramNamespace, "BPMNEdge", BpmnDiPrefix)
                .With("id", newFlowId + "_di")
                .With("bpmnElement", newFlowId)
                .With(Waypoint(taskRightX, taskMidY))
                .With(Waypoint(targetX, targetY))
        );

        return true;
    }

    private static XmlNewElement Waypoint(int x, int y) =>
        new XmlNewElement(FormsProcess.DiagramNamespace, "waypoint", DiPrefix)
            .With("x", x.ToString(CultureInfo.InvariantCulture))
            .With("y", y.ToString(CultureInfo.InvariantCulture));

    private static XmlSourceElement? FindDiagramElement(XmlSourceElement plane, string localName, string bpmnElement)
    {
        foreach (XmlSourceElement child in plane.Children)
        {
            if (child.LocalName == localName && child.Attribute(string.Empty, "bpmnElement")?.Value == bpmnElement)
            {
                return child;
            }
        }

        return null;
    }

    private static bool TryGetBounds(
        XmlSourceElement? shape,
        out double x,
        out double y,
        out double width,
        out double height
    )
    {
        x = y = width = height = 0;
        if (shape is null)
        {
            return false;
        }

        XmlSourceElement? bounds = null;
        foreach (XmlSourceElement child in shape.Children)
        {
            if (child.LocalName == "Bounds")
            {
                bounds = child;
                break;
            }
        }

        return bounds is not null
            && TryDouble(bounds.Attribute(string.Empty, "x"), out x)
            && TryDouble(bounds.Attribute(string.Empty, "y"), out y)
            && TryDouble(bounds.Attribute(string.Empty, "width"), out width)
            && TryDouble(bounds.Attribute(string.Empty, "height"), out height);
    }

    private static bool TryDouble(XmlSourceAttribute? attribute, out double value)
    {
        value = 0;
        return attribute is not null
            && double.TryParse(attribute.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private void Own(ProcessTaskEntry task)
    {
        SerializationCompat.ThrowIfNull(task, nameof(task));
        if (!ReferenceEquals(task.Document, _edit.Document))
        {
            throw new ArgumentException("The task is not from the document being changed.", nameof(task));
        }
    }

    private void Own(FormsProcessDocument document)
    {
        if (!ReferenceEquals(document, _edit.Document))
        {
            throw new ArgumentException("The element is not from the document being changed.", nameof(document));
        }
    }
}
