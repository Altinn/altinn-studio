using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The process file of a forms app as it is written, whichever version of the app library reads it. It knows where
/// things are written and nothing of what they mean: the parser of a version gives what that version reads, and the
/// writer of a version changes it through <see cref="Edit"/>.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class FormsProcessDocument : IAppDocument
{
    private const string Definitions = "definitions";
    private const string Process = "process";

    private readonly XmlSource _xml;

    private FormsProcessDocument(TextContent content, XmlSource xml)
    {
        Content = content;
        _xml = xml;
        var problems = new List<AppFileProblem>();
        var elements = new List<ProcessElementEntry>();
        var tasks = new List<ProcessTaskEntry>();
        var flows = new List<SequenceFlowEntry>();
        var gateways = new List<ExclusiveGatewayEntry>();
        var endEvents = new List<ProcessEndEventEntry>();
        XmlSourceElement? processElement = null;
        if (!xml.Root.Is(FormsProcess.BpmnNamespace, Definitions))
        {
            problems.Add(new AppFileProblem(AppFileProblemKind.WrongType, "/", Range(xml.Root)));
        }
        else
        {
            XmlSourceElement? process = null;
            foreach (XmlSourceElement child in xml.Root.Children)
            {
                if (!child.Is(FormsProcess.BpmnNamespace, Process))
                {
                    continue;
                }

                if (process is not null)
                {
                    problems.Add(Problem(AppFileProblemKind.Repeated, child));
                    process = null;
                    break;
                }

                process = child;
            }

            if (process is null && problems.Count == 0)
            {
                problems.Add(Problem(AppFileProblemKind.Missing, xml.Root));
            }

            processElement = process;
            foreach (XmlSourceElement child in process?.Children ?? [])
            {
                elements.Add(new ProcessElementEntry(this, child, elements.Count, Range(child)));
                ProcessTaskElement? element =
                    child.Is(FormsProcess.BpmnNamespace, "task") ? ProcessTaskElement.Task
                    : child.Is(FormsProcess.BpmnNamespace, "serviceTask") ? ProcessTaskElement.ServiceTask
                    : null;
                if (element is { } kind)
                {
                    tasks.Add(new ProcessTaskEntry(this, child, kind, tasks.Count, Range(child)));
                }
                else if (child.Is(FormsProcess.BpmnNamespace, SequenceFlowEntry.Element))
                {
                    flows.Add(new SequenceFlowEntry(this, child, flows.Count, Range(child)));
                }
                else if (child.Is(FormsProcess.BpmnNamespace, ExclusiveGatewayEntry.Element))
                {
                    gateways.Add(new ExclusiveGatewayEntry(this, child, gateways.Count, Range(child)));
                }
                else if (child.Is(FormsProcess.BpmnNamespace, "endEvent"))
                {
                    endEvents.Add(new ProcessEndEventEntry(this, child, endEvents.Count, Range(child)));
                }
            }
        }

        ProcessElement = processElement;
        DiagramPlane = FindDescendant(xml.Root, "BPMNPlane");
        Elements = [.. elements];
        Tasks = [.. tasks];
        SequenceFlows = [.. flows];
        ExclusiveGateways = [.. gateways];
        EndEvents = [.. endEvents];
        Problems = [.. problems];
    }

    private static XmlSourceElement? FindDescendant(XmlSourceElement root, string localName)
    {
        foreach (XmlSourceElement child in root.Children)
        {
            if (child.LocalName == localName)
            {
                return child;
            }

            if (FindDescendant(child, localName) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// The value of every Altinn extension element in the file that holds a text and no element, in document order
    /// and trimmed: what the configuration names, such as data types, wherever in the file it is written.
    /// </summary>
    public ValueList<string> ExtensionValues()
    {
        var values = new System.Collections.Generic.List<string>();
        AddExtensionValues(_xml.Root, values);
        return [.. values];
    }

    private static void AddExtensionValues(XmlSourceElement element, System.Collections.Generic.List<string> values)
    {
        if (element.Children.Count == 0)
        {
            string value = element.Text.Trim();
            if (element.NamespaceUri == FormsProcess.AltinnNamespace && value.Length > 0)
            {
                values.Add(value);
            }

            return;
        }

        foreach (XmlSourceElement child in element.Children)
        {
            AddExtensionValues(child, values);
        }
    }

    /// <summary>The text of the file.</summary>
    public TextContent Content { get; }

    /// <summary>Every direct child element of the process, in document order.</summary>
    public ValueList<ProcessElementEntry> Elements { get; }

    /// <summary>Whether the process file includes a BPMN diagram plane.</summary>
    public bool HasDiagram => DiagramPlane is not null;

    internal XmlSourceElement Root => _xml.Root;

    internal XmlSourceElement? ProcessElement { get; }

    internal XmlSourceElement? DiagramPlane { get; }

    /// <summary>
    /// The tasks of the process, each a place to read from and to write to, in the order they are written. Empty when
    /// <see cref="Problems"/> says why the process could not be found.
    /// </summary>
    public ValueList<ProcessTaskEntry> Tasks { get; }

    /// <summary>
    /// The sequence flows of the process, which lead an instance from one element to the next, in the order they are
    /// written. Empty when <see cref="Problems"/> says why the process could not be found.
    /// </summary>
    public ValueList<SequenceFlowEntry> SequenceFlows { get; }

    /// <summary>
    /// The exclusive gateways of the process, in the order they are written. The app library reads no other kind of
    /// gateway. Empty when <see cref="Problems"/> says why the process could not be found.
    /// </summary>
    public ValueList<ExclusiveGatewayEntry> ExclusiveGateways { get; }

    /// <summary>
    /// The end events of the process, each a place to read from, in the order they are written. Empty when
    /// <see cref="Problems"/> says why the process could not be found.
    /// </summary>
    public ValueList<ProcessEndEventEntry> EndEvents { get; }

    /// <summary>
    /// What kept the document from finding its parts: a file that is not a process definition, or one with no process
    /// or more than one.
    /// </summary>
    public ValueList<AppFileProblem> Problems { get; }

    /// <summary>Parses the bytes of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        ReadOnlySpan<byte> utf8,
        [NotNullWhen(true)] out FormsProcessDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    ) =>
        XmlAppFile.TryRead(
            utf8,
            ignoreDocumentType: false,
            static (text, xml) => new FormsProcessDocument(text, xml),
            out document,
            out error
        );

    /// <summary>Starts a set of changes to the file, for one or more writers.</summary>
    public AppFileEdit Edit() => new(this, Content, _xml);

    /// <summary>
    /// Whether something in the process names one of the elements with these ids, other than the flows and what the
    /// elements list as <c>incoming</c> and <c>outgoing</c>: an association or an event that points at it, or a setting
    /// of another task. What the elements themselves hold does not count.
    /// </summary>
    public bool NamesBesideFlows(ICollection<string> ids)
    {
        SerializationCompat.ThrowIfNull(ids, nameof(ids));
        foreach (XmlSourceElement element in ProcessElement?.Children ?? [])
        {
            if (
                !element.Is(FormsProcess.BpmnNamespace, SequenceFlowEntry.Element)
                && !(element.Attribute(string.Empty, "id") is { } id && ids.Contains(id.Value))
                && Names(element, ids)
            )
            {
                return true;
            }
        }

        return false;
    }

    private static bool Names(XmlSourceElement element, ICollection<string> ids)
    {
        if (element.LocalName is "incoming" or "outgoing")
        {
            return false;
        }

        foreach (XmlSourceAttribute attribute in element.Attributes)
        {
            if (
                attribute.LocalName is "sourceRef" or "targetRef" or "attachedToRef"
                && ids.Contains(attribute.Value.Trim())
            )
            {
                return true;
            }
        }

        if (element.Children.Count == 0)
        {
            return ids.Contains(element.Text.Trim());
        }

        foreach (XmlSourceElement child in element.Children)
        {
            if (Names(child, ids))
            {
                return true;
            }
        }

        return false;
    }

    // Where an element is written. Parsers ask when they have a problem to report.
    internal TextRange Range(XmlSourceElement element)
    {
        using var lines = new TextLines(Content.Value);
        return lines.Range(element.Start, element.End);
    }

    private AppFileProblem Problem(AppFileProblemKind kind, XmlSourceElement at) =>
        new(kind, "/" + Definitions + "/" + Process, Range(at));
}

/// <summary>The element a task of a process is written as.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum ProcessTaskElement
{
    /// <summary><c>bpmn:task</c>, which an instance stays at until something moves it on.</summary>
    Task,

    /// <summary><c>bpmn:serviceTask</c>, which the app carries out and moves on from by itself.</summary>
    ServiceTask,
}

/// <summary>
/// One direct child element of the process element in a process file: its element name and id attribute as written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class ProcessElementEntry
{
    internal ProcessElementEntry(FormsProcessDocument document, XmlSourceElement node, int index, TextRange range)
    {
        Document = document;
        Node = node;
        Index = index;
        Range = range;
    }

    /// <summary>The position among the elements of the process, from 0.</summary>
    public int Index { get; }

    /// <summary>The local name of the element, such as <c>task</c>, <c>serviceTask</c> or <c>sequenceFlow</c>.</summary>
    public string LocalName => Node.LocalName;

    /// <summary>The <c>id</c> attribute of the element, or <c>null</c> when it has none.</summary>
    public string? Id => Node.Attribute(string.Empty, "id")?.Value;

    /// <summary>Where the element is written.</summary>
    public TextRange Range { get; }

    internal FormsProcessDocument Document { get; }

    internal XmlSourceElement Node { get; }
}

/// <summary>
/// One task of the process in a process file: a place to read from and to write to. What the task says is for the
/// parser of a version to give.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class ProcessTaskEntry
{
    internal ProcessTaskEntry(
        FormsProcessDocument document,
        XmlSourceElement node,
        ProcessTaskElement element,
        int index,
        TextRange range
    )
    {
        Document = document;
        Node = node;
        Element = element;
        Index = index;
        Range = range;
    }

    /// <summary>The position among the tasks, from 0.</summary>
    public int Index { get; }

    /// <summary>Where the task is written.</summary>
    public TextRange Range { get; }

    internal FormsProcessDocument Document { get; }

    internal XmlSourceElement Node { get; }

    internal ProcessTaskElement Element { get; }
}

/// <summary>
/// One sequence flow of the process in a process file: a place to read from. What it says is for the parser of a
/// version to give.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class SequenceFlowEntry
{
    internal const string Element = "sequenceFlow";

    internal SequenceFlowEntry(FormsProcessDocument document, XmlSourceElement node, int index, TextRange range)
    {
        Document = document;
        Node = node;
        Index = index;
        Range = range;
    }

    /// <summary>The position among the sequence flows, from 0.</summary>
    public int Index { get; }

    /// <summary>Where the sequence flow is written.</summary>
    public TextRange Range { get; }

    internal FormsProcessDocument Document { get; }

    internal XmlSourceElement Node { get; }
}

/// <summary>
/// One exclusive gateway of the process in a process file: a place to read from. What it says is for the parser of a
/// version to give.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class ExclusiveGatewayEntry
{
    internal const string Element = "exclusiveGateway";

    internal ExclusiveGatewayEntry(FormsProcessDocument document, XmlSourceElement node, int index, TextRange range)
    {
        Document = document;
        Node = node;
        Index = index;
        Range = range;
    }

    /// <summary>The position among the gateways, from 0.</summary>
    public int Index { get; }

    /// <summary>Where the gateway is written.</summary>
    public TextRange Range { get; }

    internal FormsProcessDocument Document { get; }

    internal XmlSourceElement Node { get; }
}

/// <summary>
/// One end event of the process in a process file: a place to read from. What the end event says is for the parser of
/// a version to give.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class ProcessEndEventEntry
{
    internal ProcessEndEventEntry(FormsProcessDocument document, XmlSourceElement node, int index, TextRange range)
    {
        Document = document;
        Node = node;
        Index = index;
        Range = range;
    }

    /// <summary>The position among the end events, from 0.</summary>
    public int Index { get; }

    /// <summary>Where the end event is written.</summary>
    public TextRange Range { get; }

    internal FormsProcessDocument Document { get; }

    internal XmlSourceElement Node { get; }
}
