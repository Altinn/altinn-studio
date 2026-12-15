using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Facts from the first process in a forms app. The app reads the first occurrence of each
/// single-valued extension. An editor can require an unambiguous declaration before using it.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class FormsProcess
{
    /// <summary>The namespace for the process elements.</summary>
    public const string BpmnNamespace = "http://www.omg.org/spec/BPMN/20100524/MODEL";

    /// <summary>The namespace for the app's task extensions.</summary>
    public const string AltinnNamespace = "http://altinn.no/process";

    /// <summary>BPMN shapes and edges in the diagram.</summary>
    public const string BpmnDiagramNamespace = "http://www.omg.org/spec/BPMN/20100524/DI";

    /// <summary>Diagram coordinates and bounds.</summary>
    public const string DiagramCoordinatesNamespace = "http://www.omg.org/spec/DD/20100524/DC";

    /// <summary>Diagram waypoints.</summary>
    public const string DiagramNamespace = "http://www.omg.org/spec/DD/20100524/DI";

    private static readonly XNamespace _bpmn = BpmnNamespace;
    private static readonly XNamespace _altinn = AltinnNamespace;
    private static readonly XmlReaderSettings _xmlSettings = new() { DtdProcessing = DtdProcessing.Prohibit };

    private FormsProcess(XElement? root)
    {
        if (root is null || root.Name != _bpmn + "definitions")
        {
            return;
        }

        var processes = root.Elements(_bpmn + "process").Take(2).ToArray();
        HasSingleProcess = processes.Length == 1;
        if (processes.Length != 0)
        {
            Tasks =
            [
                .. processes[0]
                    .Elements()
                    .Where(e => e.Name == _bpmn + "task" || e.Name == _bpmn + "serviceTask")
                    .Select(e => new Task(e)),
            ];
        }
    }

    /// <summary>Whether exactly one BPMN process was declared.</summary>
    public bool HasSingleProcess { get; }

    /// <summary>Task and service task declarations in document order, including any missing or repeated IDs.</summary>
    public ValueList<Task> Tasks { get; }

    /// <summary>Reads decoded process XML. Element names, task types and IDs are case-sensitive.</summary>
    /// <exception cref="XmlException">The input is malformed XML or contains a document type declaration.</exception>
    public static FormsProcess Parse(TextContent content)
    {
        SerializationCompat.ThrowIfNull(content, nameof(content));
        return Parse(content.Value);
    }

    /// <summary>Reads decoded process XML. Element names, task types and IDs are case-sensitive.</summary>
    /// <exception cref="XmlException">The input is malformed XML or contains a document type declaration.</exception>
    public static FormsProcess Parse(string content)
    {
        var body = content.Length > 0 && content[0] == '\uFEFF' ? content.Substring(1) : content;
        using var input = new StringReader(body);
        using var xml = XmlReader.Create(input, _xmlSettings);
        return new FormsProcess(XDocument.Load(xml).Root);
    }

    /// <summary>Reads decoded process XML, returning <c>null</c> when the XML is malformed or has a DTD.</summary>
    public static FormsProcess? TryParse(TextContent content)
    {
        SerializationCompat.ThrowIfNull(content, nameof(content));
        return TryParse(content.Value);
    }

    /// <summary>Reads decoded process XML, returning <c>null</c> when the XML is malformed or has a DTD.</summary>
    public static FormsProcess? TryParse(string content)
    {
        try
        {
            return Parse(content);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>A task as declared. The library version determines what it produces and what UI it needs.</summary>
    public sealed class Task
    {
        internal Task(XElement element)
        {
            Id = element.Attribute("id")?.Value;
            var extension = element.Element(_bpmn + "extensionElements")?.Element(_altinn + "taskExtension");
            var type = extension?.Element(_altinn + "taskType");
            Type = type?.Value;
            HasAmbiguousType = element
                .Elements(_bpmn + "extensionElements")
                .Elements(_altinn + "taskExtension")
                .Elements(_altinn + "taskType")
                .Any(other => other != type);

            PaymentReceipt = extension
                ?.Element(_altinn + "paymentConfig")
                ?.Element(_altinn + "paymentReceiptPdfDataType")
                ?.Value;
            var signature = extension?.Element(_altinn + "signatureConfig");
            SigningPdf = signature?.Element(_altinn + "signingPdfDataType")?.Value;
            HasSigneeProvider = signature?.Element(_altinn + "signeeProviderId") is not null;
            SigneeStates = signature?.Element(_altinn + "signeeStatesDataTypeId")?.Value;
        }

        /// <summary>The task ID as written.</summary>
        public string? Id { get; }

        /// <summary>The first task type in the selected extension.</summary>
        public string? Type { get; }

        /// <summary>Whether another task type declaration could lead to a different binding.</summary>
        public bool HasAmbiguousType { get; }

        /// <summary>The configured data type for the payment receipt.</summary>
        public string? PaymentReceipt { get; }

        /// <summary>The configured data type for the signing PDF.</summary>
        public string? SigningPdf { get; }

        /// <summary>Whether a signee provider element exists, even if empty.</summary>
        public bool HasSigneeProvider { get; }

        /// <summary>The configured data type for signee states.</summary>
        public string? SigneeStates { get; }
    }
}
