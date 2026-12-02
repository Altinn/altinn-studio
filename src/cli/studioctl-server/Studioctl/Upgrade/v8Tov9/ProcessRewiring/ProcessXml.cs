using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.ProcessRewiring;

/// <summary>
/// process.bpmn, read for taking elements out of the process and connecting what was on either side. Saving keeps the
/// file as written: a removed element takes its indentation with it, and nothing else is reformatted, so the diff
/// shows only what the upgrade removed.
/// </summary>
internal sealed class ProcessXml
{
    internal const string ProcessPath = "config/process/process.bpmn";

    private static readonly XNamespace _bpmnNs = "http://www.omg.org/spec/BPMN/20100524/MODEL";
    private static readonly XNamespace _altinnNs = "http://altinn.no/process";

    private readonly string _path;
    private readonly string _text;
    private readonly bool _hadBom;
    private readonly XDocument _doc;
    private readonly XElement? _plane;

    private ProcessXml(string path, string text, bool hadBom, XDocument doc, XElement process)
    {
        _path = path;
        _text = text;
        _hadBom = hadBom;
        _doc = doc;
        Process = process;
        _plane = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "BPMNPlane");
    }

    public XElement Process { get; }

    /// <summary>The app folder, the one with config/process/process.bpmn in it.</summary>
    public string AppFolder => Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(_path))) ?? "";

    /// <summary>
    /// Reads the app's process.bpmn. Returns no process and no problem when the app has none, and a problem when the
    /// file cannot be read or has more than one process.
    /// </summary>
    public static (ProcessXml? Process, string? Problem) Load(string projectFolder)
    {
        var path = AppFiles.Resolve(projectFolder, ProcessPath);
        if (path is null)
            return (null, null);

        string text;
        bool hadBom;
        XDocument doc;
        try
        {
            (text, hadBom) = Utf8TextFile.Decode(File.ReadAllBytes(path));
            doc = XDocument.Parse(text, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
        }
        catch (Exception ex) when (ex is DecoderFallbackException or XmlException)
        {
            return (null, $"Could not read {ProcessPath} ({ex.Message})");
        }

        var processes = doc.Root?.Elements(_bpmnNs + "process").ToList() ?? [];
        if (processes.Count != 1)
            return (null, $"{ProcessPath} has {processes.Count} <bpmn:process> elements, not one");

        return (new ProcessXml(path, text, hadBom, doc, processes[0]), null);
    }

    public static string? Id(XElement element) => element.Attribute("id")?.Value;

    public static string? TaskType(XElement element) =>
        element
            .Element(_bpmnNs + "extensionElements")
            ?.Element(_altinnNs + "taskExtension")
            ?.Element(_altinnNs + "taskType")
            ?.Value.Trim();

    public static bool IsExclusiveGateway([NotNullWhen(true)] XElement? element) =>
        element?.Name == _bpmnNs + "exclusiveGateway";

    public static bool IsGateway([NotNullWhen(true)] XElement? element) =>
        element is not null
        && element.Name.Namespace == _bpmnNs
        && element.Name.LocalName.EndsWith("Gateway", StringComparison.Ordinal);

    public XElement? ById(string? id) =>
        id is null ? null : Process.Elements().FirstOrDefault(e => e.Name.Namespace == _bpmnNs && Id(e) == id);

    public IEnumerable<XElement> ServiceTasks() => Process.Elements(_bpmnNs + "serviceTask");

    public IEnumerable<XElement> Tasks() => Process.Elements(_bpmnNs + "task");

    public List<XElement> Outgoing(XElement node) => FlowsWhere("sourceRef", Id(node));

    public List<XElement> Incoming(XElement node) => FlowsWhere("targetRef", Id(node));

    public XElement? Target(XElement flow) => ById(flow.Attribute("targetRef")?.Value);

    private List<XElement> FlowsWhere(string attribute, string? id) =>
        id is null
            ? []
            : Process.Elements(_bpmnNs + "sequenceFlow").Where(f => f.Attribute(attribute)?.Value == id).ToList();

    /// <summary>
    /// What a flow out of <paramref name="gateway"/> does when <c>["gatewayAction"]</c> is null, as it always is
    /// after a service task that returns no action.
    /// </summary>
    public static ActionTest Test(XElement gateway, XElement flow)
    {
        if (gateway.Attribute("default")?.Value is { } defaultId && defaultId == Id(flow))
            return ActionTest.Otherwise;
        if (flow.Element(_bpmnNs + "conditionExpression")?.Value is not { } condition)
            return ActionTest.Otherwise;
        if (IsRejectTest(condition, "equals"))
            return ActionTest.Reject;
        if (IsRejectTest(condition, "notEquals"))
            return ActionTest.NotReject;
        return ReadsGatewayAction(condition) ? ActionTest.OtherAction : ActionTest.Other;
    }

    /// <summary>
    /// Whether any flow out of <paramref name="gateway"/> other than its default reads <c>["gatewayAction"]</c>, the
    /// test the analyzer's ALTINNAPP1030 makes.
    /// </summary>
    public bool RoutesOnGatewayAction(XElement gateway) =>
        Outgoing(gateway)
            .Any(flow => Test(gateway, flow) is ActionTest.Reject or ActionTest.NotReject or ActionTest.OtherAction);

    private static bool IsRejectTest(string condition, string function) =>
        Parse(condition) is { } parsed
        && JsonNode.DeepEquals(parsed, new JsonArray(function, new JsonArray("gatewayAction"), "reject"));

    private static bool ReadsGatewayAction(string condition) =>
        Parse(condition) is { } parsed
            ? ReadsGatewayAction(parsed)
            : condition.Contains("gatewayAction", StringComparison.Ordinal);

    private static bool ReadsGatewayAction(JsonNode? node) =>
        node is JsonArray array
        && (
            (
                array.Count > 0
                && array[0] is JsonValue first
                && first.TryGetValue<string>(out var name)
                && name == "gatewayAction"
            ) || array.Any(ReadsGatewayAction)
        );

    private static JsonNode? Parse(string text)
    {
        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Points <paramref name="flow"/> at where <paramref name="replaced"/> led, and joins their diagram edges: the
    /// flow's waypoints up to the element in between, then the replaced flow's from there on.
    /// </summary>
    public void Retarget(XElement flow, XElement replaced)
    {
        var flowId = Id(flow) ?? "";
        var replacedId = Id(replaced) ?? "";
        flow.SetAttributeValue("targetRef", replaced.Attribute("targetRef")?.Value);
        if (Target(replaced) is { } target)
        {
            foreach (var listing in target.Elements(_bpmnNs + "incoming").Where(e => e.Value.Trim() == replacedId))
                listing.Value = flowId;
        }

        if (Edge(flowId) is not { } edge || Edge(replacedId) is not { } replacedEdge)
            return;
        var waypoints = edge.Elements().Where(e => e.Name.LocalName == "waypoint").ToList();
        var continued = replacedEdge.Elements().Where(e => e.Name.LocalName == "waypoint").Skip(1).ToList();
        if (waypoints.Count < 2 || continued.Count == 0)
            return;

        var indentation = (waypoints[^1].PreviousNode as XText)?.Value;
        RemoveWithIndentation(waypoints[^1]);
        var last = waypoints[^2];
        foreach (var waypoint in continued)
        {
            var copy = new XElement(waypoint);
            if (indentation is not null)
            {
                last.AddAfterSelf(new XText(indentation), copy);
            }
            else
            {
                last.AddAfterSelf(copy);
            }
            last = copy;
        }
    }

    /// <summary>Takes <paramref name="flowId"/> out of the <c>incoming</c> or <c>outgoing</c> list of a node.</summary>
    public static void Unlist(XElement? node, string direction, string? flowId)
    {
        foreach (var listing in node?.Elements(_bpmnNs + direction).Where(e => e.Value.Trim() == flowId).ToList() ?? [])
            RemoveWithIndentation(listing);
    }

    /// <summary>Removes the elements and their shapes and edges in the diagram.</summary>
    public void Remove(params XElement[] elements)
    {
        foreach (var element in elements)
        {
            var id = Id(element);
            RemoveWithIndentation(element);
            if (id is null || _plane is null)
                continue;
            foreach (
                var diagramElement in _plane.Elements().Where(e => e.Attribute("bpmnElement")?.Value == id).ToList()
            )
                RemoveWithIndentation(diagramElement);
        }
    }

    private XElement? Edge(string flowId) =>
        _plane
            ?.Elements()
            .FirstOrDefault(e => e.Name.LocalName == "BPMNEdge" && e.Attribute("bpmnElement")?.Value == flowId);

    private static void RemoveWithIndentation(XElement element)
    {
        if (element.PreviousNode is XText text && string.IsNullOrWhiteSpace(text.Value))
            text.Remove();
        element.Remove();
    }

    /// <summary>
    /// Writes the process back with the text around the root element as it was. Returns a problem, and writes
    /// nothing, when the written text would not read back as the same document.
    /// </summary>
    public async Task<string?> Save()
    {
        if (_doc.Root is not IXmlLineInfo rootStart || !rootStart.HasLineInfo())
            return $"Could not find the root element of {ProcessPath}";

        var newline = _text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var body = new StringBuilder();
        // NewLineHandling.None writes the line breaks the reader turned into \n as \n on every platform. The default
        // writes them as Environment.NewLine, which would double the \r of a CRLF file on Windows.
        var settings = new XmlWriterSettings { OmitXmlDeclaration = true, NewLineHandling = NewLineHandling.None };
        using (var writer = XmlWriter.Create(body, settings))
        {
            _doc.Root.WriteTo(writer);
        }
        var written = body.ToString();
        if (newline != "\n")
            written = written.Replace("\n", newline, StringComparison.Ordinal);

        var trimmed = _text.TrimEnd();
        var updated = _text[..RootOffset(rootStart)] + written + _text[trimmed.Length..];

        XDocument reread;
        try
        {
            reread = XDocument.Parse(updated, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException ex)
        {
            return $"Could not write {ProcessPath} as it was read ({ex.Message})";
        }

        if (!XNode.DeepEquals(_doc, reread))
            return $"Could not write {ProcessPath} as it was read";

        await Utf8TextFile.Write(_path, updated, _hadBom);
        return null;
    }

    /// <summary>
    /// The offset of the root element's <c>&lt;</c>. The line position the reader gives is that of the name, one
    /// past the <c>&lt;</c>, counted from 1.
    /// </summary>
    private int RootOffset(IXmlLineInfo rootStart)
    {
        var offset = 0;
        for (var line = 1; line < rootStart.LineNumber; line++)
            offset = _text.IndexOf('\n', offset) + 1;
        return offset + rootStart.LinePosition - 2;
    }
}

/// <summary>What a flow out of a gateway does when <c>["gatewayAction"]</c> is null.</summary>
internal enum ActionTest
{
    /// <summary><c>["equals",["gatewayAction"],"reject"]</c>: never taken.</summary>
    Reject,

    /// <summary><c>["notEquals",["gatewayAction"],"reject"]</c>: always taken.</summary>
    NotReject,

    /// <summary>The gateway's default, or a flow without a condition: taken when no condition holds.</summary>
    Otherwise,

    /// <summary>Another condition that reads <c>["gatewayAction"]</c>.</summary>
    OtherAction,

    /// <summary>A condition that does not read <c>["gatewayAction"]</c>.</summary>
    Other,
}
