using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.ProcessRewiring;

/// <summary>
/// process.bpmn, read for taking elements out of the process and connecting what was on either side. Each change is
/// made to the document and, as an edit, to the text read, and saving writes the edited text: a removed element takes
/// its indentation with it, and nothing else in the file changes, so the diff shows only what the upgrade did.
/// </summary>
internal sealed class ProcessXml
{
    internal const string ProcessPath = "config/process/process.bpmn";

    private static readonly XNamespace _bpmnNs = "http://www.omg.org/spec/BPMN/20100524/MODEL";
    private static readonly XNamespace _altinnNs = "http://altinn.no/process";

    /// <summary>One attribute of a start tag, from where the one before it ends.</summary>
    private static readonly Regex _attribute = new(
        """\G\s+(?<name>[^\s=/>]+)\s*=\s*(?:"(?<value>[^"]*)"|'(?<value>[^']*)')""",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );

    private readonly string _path;
    private readonly string _text;
    private readonly bool _hadBom;
    private readonly XDocument _doc;
    private readonly XElement? _plane;
    private readonly Dictionary<XElement, Span>? _spans;
    private readonly List<Edit> _edits = [];
    private bool _unsupported;

    private ProcessXml(string path, string text, bool hadBom, XDocument doc, XElement process)
    {
        _path = path;
        _text = text;
        _hadBom = hadBom;
        _doc = doc;
        Process = process;
        _plane = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "BPMNPlane");
        _spans = FindSpans(text, doc);
        _unsupported = _spans is null;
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

        return Create(path, text, hadBom, doc);
    }

    private static (ProcessXml? Process, string? Problem) Create(string path, string text, bool hadBom, XDocument doc)
    {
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
        && JsonNode.DeepEquals(Normalized(parsed), new JsonArray(function, new JsonArray("gatewayAction"), "reject"));

    /// <summary>The expression with each function name trimmed, as the analyzer and the app read it.</summary>
    private static JsonNode? Normalized(JsonNode? node) =>
        node is JsonArray array
            ? new JsonArray([
                .. array.Select(
                    (item, index) =>
                        index == 0 && item is JsonValue value && value.TryGetValue<string>(out var name)
                            ? JsonValue.Create(name.Trim())
                            : Normalized(item)
                ),
            ])
            : node?.DeepClone();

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
                && name.Trim() == "gatewayAction"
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
        SetAttribute(flow, "targetRef", replaced.Attribute("targetRef")?.Value);
        if (Target(replaced) is { } target)
        {
            foreach (var listing in target.Elements(_bpmnNs + "incoming").Where(e => e.Value.Trim() == replacedId))
                SetText(listing, flowId);
        }

        if (Edge(flowId) is not { } edge || Edge(replacedId) is not { } replacedEdge)
            return;
        var waypoints = edge.Elements().Where(e => e.Name.LocalName == "waypoint").ToList();
        var continued = replacedEdge.Elements().Where(e => e.Name.LocalName == "waypoint").Skip(1).ToList();
        if (waypoints.Count < 2 || continued.Count == 0)
            return;

        var indentation = (waypoints[^1].PreviousNode as XText)?.Value;
        var indentationText =
            _spans?.TryGetValue(waypoints[^1], out var removedSpan) == true
                ? _text[WhitespaceBefore(removedSpan.Start)..removedSpan.Start]
                : "";
        RemoveWithIndentation(waypoints[^1]);
        var last = waypoints[^2];
        var inserted = new StringBuilder();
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

            if (_spans?.TryGetValue(waypoint, out var span) != true)
            {
                _unsupported = true;
                return;
            }
            inserted.Append(indentationText);
            // The waypoint's text names its prefix as the edge it comes from binds it, which the edge it goes to may not.
            if (
                waypoint.GetPrefixOfNamespace(waypoint.Name.Namespace)
                == waypoints[^2].GetPrefixOfNamespace(waypoint.Name.Namespace)
            )
            {
                inserted.Append(_text, span.Start, span.End - span.Start);
            }
            else if (
                !waypoint.HasElements
                && waypoint.Attributes().All(a => a.Name.Namespace == XNamespace.None)
                && _spans?.TryGetValue(waypoints[^2], out var sibling) == true
            )
            {
                var nameEnd = _text.IndexOfAny([' ', '\t', '\r', '\n', '/', '>'], sibling.Start + 1);
                var name = _text[(sibling.Start + 1)..nameEnd];
                inserted.Append('<').Append(name);
                foreach (var attribute in waypoint.Attributes())
                    inserted.Append(' ').Append(attribute);
                inserted.Append(" />");
            }
            else
            {
                _unsupported = true;
                return;
            }
        }

        if (_spans?.TryGetValue(waypoints[^2], out var after) != true)
        {
            _unsupported = true;
            return;
        }
        _edits.Add(new Edit(after.End, after.End, inserted.ToString()));
    }

    /// <summary>Takes <paramref name="flowId"/> out of the <c>incoming</c> or <c>outgoing</c> list of a node.</summary>
    public void Unlist(XElement? node, string direction, string? flowId)
    {
        foreach (var listing in node?.Elements(_bpmnNs + direction).Where(e => e.Value.Trim() == flowId).ToList() ?? [])
            RemoveWithIndentation(listing);
    }

    /// <summary>
    /// Whether something other than a sequence flow refers to one of the elements, such as an association that links a
    /// text annotation to it, or a boundary event attached to it. Removing the elements would leave it pointing at
    /// nothing.
    /// </summary>
    public bool IsReferencedBesideFlows(IReadOnlyCollection<XElement> elements)
    {
        var ids = elements.Select(Id).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return Process
            .Descendants()
            .Where(e => e.Name.LocalName != "sequenceFlow" && !e.AncestorsAndSelf().Any(elements.Contains))
            .Any(e =>
                e.Attributes()
                    .Any(a =>
                        a.Name.LocalName is "sourceRef" or "targetRef" or "attachedToRef"
                        && ids.Contains(a.Value.Trim())
                    )
                || e.Name.LocalName is "sourceRef" or "targetRef" && ids.Contains(e.Value.Trim())
            );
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

    private void RemoveWithIndentation(XElement element)
    {
        if (element.PreviousNode is XText text && string.IsNullOrWhiteSpace(text.Value))
            text.Remove();
        element.Remove();

        if (_spans?.TryGetValue(element, out var span) != true)
        {
            _unsupported = true;
            return;
        }
        _edits.Add(new Edit(WhitespaceBefore(span.Start), span.End, ""));
    }

    private void SetAttribute(XElement element, string name, string? value)
    {
        element.SetAttributeValue(name, value);
        if (value is null || _spans?.TryGetValue(element, out var span) != true)
        {
            _unsupported = true;
            return;
        }

        var startTag = _text[span.Start..span.StartTagEnd];
        var nameEnd = startTag.AsSpan(1).IndexOfAny(" \t\r\n") + 1;
        var match = nameEnd > 0 ? _attribute.Match(startTag, nameEnd) : Match.Empty;
        while (match.Success && match.Groups["name"].Value != name)
            match = match.NextMatch();
        if (!match.Success)
        {
            _unsupported = true;
            return;
        }
        var written = match.Groups["value"];
        _edits.Add(new Edit(span.Start + written.Index, span.Start + written.Index + written.Length, Escape(value)));
    }

    private void SetText(XElement element, string value)
    {
        element.Value = value;
        if (_spans?.TryGetValue(element, out var span) != true || span.EndTagStart == span.End)
        {
            _unsupported = true;
            return;
        }
        _edits.Add(new Edit(span.StartTagEnd, span.EndTagStart, Escape(value)));
    }

    private static string Escape(string value) =>
        value
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("'", "&apos;", StringComparison.Ordinal);

    private int WhitespaceBefore(int offset)
    {
        while (offset > 0 && _text[offset - 1] is ' ' or '\t' or '\r' or '\n')
            offset--;
        return offset;
    }

    /// <summary>
    /// Writes the edits into the text as it was read, so the rest of the file keeps its bytes, and reads the result
    /// for the next change. Returns a problem when an edit could not be placed in the text or the result would not
    /// read back as the edited process.
    /// </summary>
    public (ProcessXml? Process, string? Problem) Commit()
    {
        if (_unsupported || ApplyEdits() is not { } updated)
            return (null, $"Could not edit {ProcessPath} in place");

        XDocument reread;
        try
        {
            reread = XDocument.Parse(updated, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            return (null, $"Could not edit {ProcessPath} in place ({ex.Message})");
        }

        if (!XNode.DeepEquals(_doc, reread))
            return (null, $"Could not edit {ProcessPath} in place");
        return Create(_path, updated, _hadBom, reread);
    }

    /// <summary>
    /// Writes the process as it was read, with the changes committed before: to a file beside it first, so that a
    /// failed write leaves the process as it was.
    /// </summary>
    public async Task Save()
    {
        var written = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await Utf8TextFile.Write(written, _text, _hadBom);
            File.Move(written, _path, overwrite: true);
        }
        finally
        {
            File.Delete(written);
        }
    }

    /// <summary>
    /// The text with the edits in. An edit inside a removed element goes with it; one that overlaps another edit in
    /// part gives null.
    /// </summary>
    private string? ApplyEdits()
    {
        var ordered = _edits
            .OrderBy(edit => edit.Start)
            .ThenBy(edit => edit.End == edit.Start ? 0 : 1)
            .ThenByDescending(edit => edit.End);
        var result = new StringBuilder(_text.Length);
        var cursor = 0;
        foreach (var edit in ordered)
        {
            if (edit.Start < cursor)
            {
                if (edit.End <= cursor)
                    continue;
                return null;
            }
            result.Append(_text, cursor, edit.Start - cursor).Append(edit.Text);
            cursor = edit.End;
        }
        result.Append(_text, cursor, _text.Length - cursor);
        return result.ToString();
    }

    /// <summary>
    /// Where each element is in the text: from its start tag's <c>&lt;</c>, to after its start tag and to after its
    /// end tag. Null when the reader and the document do not agree on the elements.
    /// </summary>
    private static Dictionary<XElement, Span>? FindSpans(string text, XDocument doc)
    {
        if (doc.Root is null)
            return null;

        // The reader counts \r\n, \n and a lone \r as a line break.
        var lineStarts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n' || (text[i] == '\r' && (i + 1 == text.Length || text[i + 1] != '\n')))
                lineStarts.Add(i + 1);
        }

        var elements = doc.Root.DescendantsAndSelf().ToList();
        var next = 0;
        var spans = new Dictionary<XElement, Span>();
        var open = new Stack<(XElement Element, int Start, int StartTagEnd)>();
        try
        {
            using var reader = XmlReader.Create(new StringReader(text));
            var position = (IXmlLineInfo)reader;
            // The reader gives the position of the name, one past the < of a start tag and two past the </ of an end
            // tag, counted from 1.
            int NameOffset() => lineStarts[position.LineNumber - 1] + position.LinePosition - 1;
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    if (
                        next == elements.Count
                        || elements[next].Name != XName.Get(reader.LocalName, reader.NamespaceURI)
                    )
                        return null;
                    var element = elements[next++];
                    var start = NameOffset() - 1;
                    if (
                        start < 0
                        || text[start] != '<'
                        || FindStartTagEnd(text, start) is not (> 0 and var startTagEnd)
                    )
                        return null;
                    if (reader.IsEmptyElement)
                        spans[element] = new Span(start, startTagEnd, startTagEnd, startTagEnd);
                    else
                        open.Push((element, start, startTagEnd));
                }
                else if (reader.NodeType == XmlNodeType.EndElement && open.TryPop(out var opened))
                {
                    var endTagStart = NameOffset() - 2;
                    if (
                        endTagStart < 0
                        || text[endTagStart] != '<'
                        || text.IndexOf('>', endTagStart) is not (>= 0 and var close)
                    )
                        return null;
                    spans[opened.Element] = new Span(opened.Start, opened.StartTagEnd, endTagStart, close + 1);
                }
            }
        }
        catch (XmlException)
        {
            return null;
        }

        return next == elements.Count && open.Count == 0 ? spans : null;
    }

    /// <summary>The offset after the <c>&gt;</c> of the start tag at <paramref name="start"/>, or -1.</summary>
    private static int FindStartTagEnd(string text, int start)
    {
        char? quote = null;
        for (var i = start + 1; i < text.Length; i++)
        {
            var c = text[i];
            if (quote is { } open)
            {
                if (c == open)
                    quote = null;
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '>')
            {
                return i + 1;
            }
        }
        return -1;
    }

    /// <summary>Where an element is in the text read. The three ends are the same for an empty element.</summary>
    private readonly record struct Span(int Start, int StartTagEnd, int EndTagStart, int End);

    /// <summary>Replaces the text from <paramref name="Start"/> up to <paramref name="End"/>.</summary>
    private readonly record struct Edit(int Start, int End, string Text);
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
