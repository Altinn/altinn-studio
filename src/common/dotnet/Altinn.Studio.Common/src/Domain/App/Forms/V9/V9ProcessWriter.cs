using System;
using System.Globalization;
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
    private const int PdfShapeWidth = 100;
    private const int PdfShapeHeight = 80;
    private const int PdfShapeVerticalGap = 60;

    private readonly AppFileEdit _edit;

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
        if (ProcessTaskParsing.TaskTypeElement(task) is { } written)
        {
            _edit.Xml.SetText(written, taskType);
            return;
        }

        var type = new XmlNewElement(FormsProcess.AltinnNamespace, ProcessTaskParsing.TaskType, AltinnPrefix, taskType);
        XmlSourceElement? extensions = task.Node.Child(
            FormsProcess.BpmnNamespace,
            ProcessTaskParsing.ExtensionElements
        );
        if (extensions?.Child(FormsProcess.AltinnNamespace, ProcessTaskParsing.TaskExtension) is { } extension)
        {
            _edit.Xml.Append(extension, type);
            return;
        }

        var added = new XmlNewElement(
            FormsProcess.AltinnNamespace,
            ProcessTaskParsing.TaskExtension,
            AltinnPrefix
        ).With(type);
        if (extensions is not null)
        {
            _edit.Xml.Append(extensions, added);
            return;
        }

        _edit.Xml.Append(
            task.Node,
            new XmlNewElement(FormsProcess.BpmnNamespace, ProcessTaskParsing.ExtensionElements, BpmnPrefix).With(added)
        );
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
        if (!ProcessTaskParsing.TryFindSubformPdfConfig(task, out XmlSourceElement? config, out _))
        {
            throw new InvalidOperationException("subformPdfConfig is written more than once.");
        }

        if (config is not null)
        {
            XmlSourceElement? existing = null;
            foreach (XmlSourceElement child in config.Children)
            {
                if (!child.Is(FormsProcess.AltinnNamespace, ProcessTaskParsing.SubformUiFolder))
                {
                    continue;
                }

                if (existing is not null)
                {
                    throw new InvalidOperationException("subformUiFolder is written more than once.");
                }

                existing = child;
            }

            if (existing is not null)
            {
                _edit.Xml.SetText(existing, uiFolder);
                return;
            }

            _edit.Xml.Append(
                config,
                new XmlNewElement(
                    FormsProcess.AltinnNamespace,
                    ProcessTaskParsing.SubformUiFolder,
                    AltinnPrefix,
                    uiFolder
                )
            );
            return;
        }

        var folder = new XmlNewElement(
            FormsProcess.AltinnNamespace,
            ProcessTaskParsing.SubformUiFolder,
            AltinnPrefix,
            uiFolder
        );
        var addedConfig = new XmlNewElement(
            FormsProcess.AltinnNamespace,
            ProcessTaskParsing.SubformPdfConfig,
            AltinnPrefix
        ).With(folder);
        XmlSourceElement? extensions = task.Node.Child(
            FormsProcess.BpmnNamespace,
            ProcessTaskParsing.ExtensionElements
        );
        if (extensions?.Child(FormsProcess.AltinnNamespace, ProcessTaskParsing.TaskExtension) is { } extension)
        {
            _edit.Xml.Append(extension, addedConfig);
            return;
        }

        var addedExtension = new XmlNewElement(
            FormsProcess.AltinnNamespace,
            ProcessTaskParsing.TaskExtension,
            AltinnPrefix
        ).With(addedConfig);
        if (extensions is not null)
        {
            _edit.Xml.Append(extensions, addedExtension);
            return;
        }

        _edit.Xml.Append(
            task.Node,
            new XmlNewElement(FormsProcess.BpmnNamespace, ProcessTaskParsing.ExtensionElements, BpmnPrefix).With(
                addedExtension
            )
        );
    }

    /// <summary>
    /// Splices a <c>pdf</c> service task onto <paramref name="flow"/>: redirects <paramref name="flow"/> to
    /// <paramref name="pdfTaskId"/>, inserts the service task after <paramref name="sourceAnchor"/>, inserts
    /// <paramref name="newFlowId"/> from <paramref name="pdfTaskId"/> to the original target, and updates the original
    /// target's <c>incoming</c> hint when it matches <paramref name="flow"/>.
    /// </summary>
    public void InsertPdfServiceTask(
        SequenceFlowEntry flow,
        ProcessElementEntry sourceAnchor,
        string pdfTaskId,
        string pdfTaskName,
        string newFlowId,
        string? autoPdfTaskId
    )
    {
        SerializationCompat.ThrowIfNull(flow, nameof(flow));
        SerializationCompat.ThrowIfNull(sourceAnchor, nameof(sourceAnchor));
        SerializationCompat.ThrowIfNull(pdfTaskId, nameof(pdfTaskId));
        SerializationCompat.ThrowIfNull(pdfTaskName, nameof(pdfTaskName));
        SerializationCompat.ThrowIfNull(newFlowId, nameof(newFlowId));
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

        _edit.Xml.SetValue(targetRef, pdfTaskId);

        var taskExtension = new XmlNewElement(
            FormsProcess.AltinnNamespace,
            ProcessTaskParsing.TaskExtension,
            AltinnPrefix
        ).With(new XmlNewElement(FormsProcess.AltinnNamespace, ProcessTaskParsing.TaskType, AltinnPrefix, "pdf"));

        if (autoPdfTaskId is not null)
        {
            taskExtension.With(
                new XmlNewElement(FormsProcess.AltinnNamespace, "pdfConfig", AltinnPrefix).With(
                    new XmlNewElement(FormsProcess.AltinnNamespace, "autoPdfTaskIds", AltinnPrefix).With(
                        new XmlNewElement(FormsProcess.AltinnNamespace, "taskId", AltinnPrefix, autoPdfTaskId)
                    )
                )
            );
        }

        var pdfTask = new XmlNewElement(bpmnNs, "serviceTask", BpmnPrefix)
            .With("id", pdfTaskId)
            .With("name", pdfTaskName)
            .With(new XmlNewElement(bpmnNs, ProcessTaskParsing.ExtensionElements, BpmnPrefix).With(taskExtension))
            .With(new XmlNewElement(bpmnNs, "incoming", BpmnPrefix, flowId))
            .With(new XmlNewElement(bpmnNs, "outgoing", BpmnPrefix, newFlowId));

        var newFlow = new XmlNewElement(bpmnNs, SequenceFlowEntry.Element, BpmnPrefix)
            .With("id", newFlowId)
            .With("sourceRef", pdfTaskId)
            .With("targetRef", originalTarget);

        _edit.Xml.InsertAfter(sourceAnchor.Node, pdfTask);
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

        int pdfX = (int)Math.Round(sx + (sw / 2.0) - (PdfShapeWidth / 2.0));
        int pdfY = (int)Math.Round(sy + sh + PdfShapeVerticalGap);
        int sourceBottomX = (int)Math.Round(sx + (sw / 2.0));
        int sourceBottomY = (int)Math.Round(sy + sh);
        int pdfTopX = pdfX + (PdfShapeWidth / 2);
        int pdfRightX = pdfX + PdfShapeWidth;
        int pdfMidY = pdfY + (PdfShapeHeight / 2);

        int targetX = pdfRightX + 80;
        int targetY = pdfMidY;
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
                        .With("x", pdfX.ToString(CultureInfo.InvariantCulture))
                        .With("y", pdfY.ToString(CultureInfo.InvariantCulture))
                        .With("width", PdfShapeWidth.ToString(CultureInfo.InvariantCulture))
                        .With("height", PdfShapeHeight.ToString(CultureInfo.InvariantCulture))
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
            _edit.Xml.Append(existingEdge, Waypoint(pdfTopX, pdfY));
        }

        _edit.Xml.Append(
            plane,
            new XmlNewElement(FormsProcess.BpmnDiagramNamespace, "BPMNEdge", BpmnDiPrefix)
                .With("id", newFlowId + "_di")
                .With("bpmnElement", newFlowId)
                .With(Waypoint(pdfRightX, pdfMidY))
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
}
