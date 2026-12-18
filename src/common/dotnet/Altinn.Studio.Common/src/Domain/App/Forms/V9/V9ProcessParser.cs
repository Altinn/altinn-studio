using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Parses the tasks, sequence flows and exclusive gateways of a <see cref="FormsProcessDocument"/> as v9 of the app library reads
/// them. Each either parses into a valid value or gives an <see cref="AppFileProblem"/>, and one that does not parse
/// does not keep the others from being parsed. v9 does not start an app with a task that does not parse.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V9ProcessParser
{
    private const string Process = "/definitions/process/";

    // The data type every PDF and subform PDF service task stores its PDFs in. The process does not name it.
    private const string PdfDataType = "ref-data-as-pdf";

    private readonly FormsProcessDocument _document;

    /// <summary>A parser of the tasks of a document.</summary>
    public V9ProcessParser(FormsProcessDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        _document = document;
    }

    /// <summary>Parses one task, or says what is wrong with it and where.</summary>
    public bool TryParse(
        ProcessTaskEntry task,
        [NotNullWhen(true)] out V9ProcessTask? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(task, nameof(task));
        if (!ReferenceEquals(task.Document, _document))
        {
            throw new ArgumentException("The task is not from the document this parser reads.", nameof(task));
        }

        value = null;
        if (!ProcessTaskParsing.TryParse(task, out string? id, out string? taskType, out problem))
        {
            return false;
        }

        string path = ProcessTaskParsing.Path(task);
        if (taskType is null)
        {
            problem = new AppFileProblem(
                AppFileProblemKind.Missing,
                path + "/" + ProcessTaskParsing.TaskType,
                task.Range
            );
            return false;
        }

        // A task of a type that the app carries out by itself has to be written as a service task.
        if (task.Element == ProcessTaskElement.Task && V9BuiltInTaskTypes.ServiceTasks.Contains(taskType))
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, path, task.Range);
            return false;
        }

        XmlSourceElement? extension = task
            .Node.Child(FormsProcess.BpmnNamespace, ProcessTaskParsing.ExtensionElements)
            ?.Child(FormsProcess.AltinnNamespace, ProcessTaskParsing.TaskExtension);
        XmlSourceElement? signing =
            taskType == "signing" ? extension?.Child(FormsProcess.AltinnNamespace, "signatureConfig") : null;
        XmlSourceElement? payment =
            taskType == "payment" ? extension?.Child(FormsProcess.AltinnNamespace, "paymentConfig") : null;

        // A signing task signs by delegation, and keeps the state of its signees, only when it names a signee
        // provider too.
        string? signeeStates = signing?.Child(FormsProcess.AltinnNamespace, "signeeProviderId") is null
            ? null
            : DataType(signing, "signeeStatesDataTypeId");

        string? paymentDataType = payment?.Child(FormsProcess.AltinnNamespace, "paymentDataType")?.Text.Trim();
        value = new V9ProcessTask(
            id,
            taskType,
            task.Element,
            DataType(signing, "signingPdfDataType"),
            signeeStates,
            DataType(payment, "paymentReceiptPdfDataType"),
            taskType is "pdf" or "subformPdf" ? PdfDataType : null,
            paymentDataType is { Length: > 0 } ? paymentDataType : null,
            taskType == "pdf" && HasDescendant(task.Node, "autoPdfTaskIds")
        );
        return true;
    }

    private static bool HasDescendant(XmlSourceElement element, string localName)
    {
        foreach (XmlSourceElement child in element.Children)
        {
            if (child.LocalName == localName || HasDescendant(child, localName))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Parses one sequence flow, or says what is wrong with it and where.</summary>
    public bool TryParse(
        SequenceFlowEntry flow,
        [NotNullWhen(true)] out V9SequenceFlow? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(flow, nameof(flow));
        if (!ReferenceEquals(flow.Document, _document))
        {
            throw new ArgumentException("The sequence flow is not from the document this parser reads.", nameof(flow));
        }

        value = null;
        string path = Process + SequenceFlowEntry.Element + "[" + (flow.Index + 1) + "]";
        if (
            !TryParseReference(flow.Node, "sourceRef", path, flow.Range, out string? source, out problem)
            || !TryParseReference(flow.Node, "targetRef", path, flow.Range, out string? target, out problem)
        )
        {
            return false;
        }

        string? id = flow.Node.Attribute(string.Empty, "id")?.Value;
        string? condition = null;
        foreach (XmlSourceElement child in flow.Node.Children)
        {
            if (child.LocalName == "conditionExpression")
            {
                condition = child.Text;
                break;
            }
        }

        value = new V9SequenceFlow(source, target, id, condition);
        return true;
    }

    /// <summary>Parses one exclusive gateway, or says what is wrong with it and where.</summary>
    public bool TryParse(
        ExclusiveGatewayEntry gateway,
        [NotNullWhen(true)] out V9ExclusiveGateway? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(gateway, nameof(gateway));
        if (!ReferenceEquals(gateway.Document, _document))
        {
            throw new ArgumentException(
                "The exclusive gateway is not from the document this parser reads.",
                nameof(gateway)
            );
        }

        string path = Process + ExclusiveGatewayEntry.Element + "[" + (gateway.Index + 1) + "]";
        if (!TryParseReference(gateway.Node, "id", path, gateway.Range, out string? id, out problem))
        {
            value = null;
            return false;
        }

        string? defaultFlowId = gateway.Node.Attribute(string.Empty, "default")?.Value;
        string? connectedDataTypeId = null;
        foreach (XmlSourceElement child in gateway.Node.Children)
        {
            if (child.LocalName != ProcessTaskParsing.ExtensionElements)
            {
                continue;
            }

            foreach (XmlSourceElement ext in child.Children)
            {
                if (ext.LocalName != "gatewayExtension")
                {
                    continue;
                }

                foreach (XmlSourceElement inner in ext.Children)
                {
                    if (inner.LocalName == "connectedDataTypeId")
                    {
                        connectedDataTypeId = inner.Text;
                        break;
                    }
                }

                if (connectedDataTypeId is not null)
                {
                    break;
                }
            }

            if (connectedDataTypeId is not null)
            {
                break;
            }
        }

        value = new V9ExclusiveGateway(id, defaultFlowId, connectedDataTypeId);
        return true;
    }

    // An attribute that names an element of the process, which has to name one.
    private static bool TryParseReference(
        XmlSourceElement node,
        string name,
        string path,
        TextRange range,
        [NotNullWhen(true)] out string? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        value = node.Attribute(string.Empty, name)?.Value;
        if (value is null || value.Length == 0)
        {
            value = null;
            problem = new AppFileProblem(AppFileProblemKind.Missing, path + "/@" + name, range);
            return false;
        }

        problem = null;
        return true;
    }

    // The data type a configuration names under an element, or null when it names none. v9 compares the id with the
    // ids of the data types exactly as written.
    private static string? DataType(XmlSourceElement? configuration, string name)
    {
        string? text = configuration?.Child(FormsProcess.AltinnNamespace, name)?.Text;
        return text is null || text.Length == 0 ? null : text;
    }

    /// <summary>Parses one end event, or says what is wrong with it and where.</summary>
    public bool TryParse(
        ProcessEndEventEntry endEvent,
        [NotNullWhen(true)] out V9ProcessEndEvent? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(endEvent, nameof(endEvent));
        if (!ReferenceEquals(endEvent.Document, _document))
        {
            throw new ArgumentException("The end event is not from the document this parser reads.", nameof(endEvent));
        }

        string? id = endEvent.Node.Attribute(string.Empty, "id")?.Value;
        if (id is null || id.Length == 0)
        {
            value = null;
            problem = new AppFileProblem(
                AppFileProblemKind.Missing,
                "/definitions/process/endEvent[" + (endEvent.Index + 1) + "]/@id",
                endEvent.Range
            );
            return false;
        }

        value = new V9ProcessEndEvent(id);
        problem = null;
        return true;
    }

    /// <summary>
    /// Parses the v9 <c>subformPdfConfig</c> of a task (<c>subformUiFolder</c>). Gives <c>null</c> when the task has
    /// no <c>subformUiFolder</c>.
    /// </summary>
    public bool TryParseSubformPdfConfig(
        ProcessTaskEntry task,
        out string? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(task, nameof(task));
        if (!ReferenceEquals(task.Document, _document))
        {
            throw new ArgumentException("The task is not from the document this parser reads.", nameof(task));
        }

        value = null;
        if (
            !ProcessTaskParsing.TryFindExtensionChild(
                task,
                ProcessTaskParsing.SubformPdfConfig,
                out XmlSourceElement? config,
                out problem
            )
        )
        {
            return false;
        }

        if (config is null)
        {
            return true;
        }

        string folderPath =
            ProcessTaskParsing.Path(task)
            + "/"
            + ProcessTaskParsing.SubformPdfConfig
            + "/"
            + ProcessTaskParsing.SubformUiFolder;
        if (
            !ProcessTaskParsing.TryFindChild(
                config,
                ProcessTaskParsing.SubformUiFolder,
                out var uiFolder,
                out var repeated
            )
        )
        {
            problem = new AppFileProblem(AppFileProblemKind.Repeated, folderPath, task.Document.Range(repeated));
            return false;
        }
        if (uiFolder is null)
        {
            return true;
        }

        string folder = uiFolder.Text.Trim();
        if (folder.Length == 0)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, folderPath, task.Document.Range(uiFolder));
            return false;
        }

        value = folder;
        return true;
    }

    /// <summary>
    /// Parses the <c>signatureConfig</c> of a task, whatever its type: the sign action stores a signature in a task
    /// of any type that has one. Gives <c>null</c> when the task has none.
    /// </summary>
    public bool TryParseSignatureConfig(
        ProcessTaskEntry task,
        out V9SignatureConfig? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(task, nameof(task));
        if (!ReferenceEquals(task.Document, _document))
        {
            throw new ArgumentException("The task is not from the document this parser reads.", nameof(task));
        }

        value = null;
        if (
            !ProcessTaskParsing.TryFindExtensionChild(
                task,
                ProcessTaskParsing.SignatureConfig,
                out XmlSourceElement? config,
                out problem
            )
        )
        {
            return false;
        }

        if (config is null)
        {
            return true;
        }

        string path = ProcessTaskParsing.Path(task) + "/" + ProcessTaskParsing.SignatureConfig + "/";
        if (
            !TryFindSetting(task, config, path, ProcessTaskParsing.SignatureDataType, out var signatures, out problem)
            || !TryFindSetting(
                task,
                config,
                path,
                ProcessTaskParsing.SigneeStatesDataType,
                out var signeeStates,
                out problem
            )
            || !TryFindSetting(task, config, path, ProcessTaskParsing.SigneeProvider, out var provider, out problem)
            || !TryFindSetting(
                task,
                config,
                path,
                ProcessTaskParsing.RunDefaultValidator,
                out var validator,
                out problem
            )
        )
        {
            return false;
        }

        bool runs = false;
        if (validator is not null)
        {
            // The app reads the value as XML writes a boolean.
            switch (validator.Text.Trim())
            {
                case "true":
                case "1":
                    runs = true;
                    break;
                case "false":
                case "0":
                    break;
                default:
                    problem = new AppFileProblem(
                        AppFileProblemKind.WrongType,
                        path + ProcessTaskParsing.RunDefaultValidator,
                        task.Document.Range(validator)
                    );
                    return false;
            }
        }

        value = new V9SignatureConfig(
            Named(signatures),
            Named(signeeStates),
            Named(provider) is not null,
            runs,
            validator is not null
        );
        return true;

        static string? Named(XmlSourceElement? element) =>
            element is null || element.Text.Length == 0 ? null : element.Text;
    }

    private static bool TryFindSetting(
        ProcessTaskEntry task,
        XmlSourceElement config,
        string path,
        string name,
        out XmlSourceElement? found,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        if (ProcessTaskParsing.TryFindChild(config, name, out found, out var repeated))
        {
            problem = null;
            return true;
        }

        problem = new AppFileProblem(AppFileProblemKind.Repeated, path + name, task.Document.Range(repeated));
        return false;
    }

    /// <summary>
    /// The actions a task lists, as written and in their order. The app frontend offers an action in a task that
    /// lists it.
    /// </summary>
    public ValueList<string> Actions(ProcessTaskEntry task)
    {
        SerializationCompat.ThrowIfNull(task, nameof(task));
        if (!ReferenceEquals(task.Document, _document))
        {
            throw new ArgumentException("The task is not from the document this parser reads.", nameof(task));
        }

        var actions = new System.Collections.Generic.List<string>();
        foreach (XmlSourceElement extensions in task.Node.Children)
        {
            if (!extensions.Is(FormsProcess.BpmnNamespace, ProcessTaskParsing.ExtensionElements))
            {
                continue;
            }

            foreach (XmlSourceElement extension in extensions.Children)
            {
                if (!extension.Is(FormsProcess.AltinnNamespace, ProcessTaskParsing.TaskExtension))
                {
                    continue;
                }

                foreach (XmlSourceElement list in extension.Children)
                {
                    if (!list.Is(FormsProcess.AltinnNamespace, "actions"))
                    {
                        continue;
                    }

                    foreach (XmlSourceElement action in list.Children)
                    {
                        if (action.Is(FormsProcess.AltinnNamespace, "action"))
                        {
                            actions.Add(action.Text);
                        }
                    }
                }
            }
        }

        return [.. actions];
    }

    /// <summary>
    /// Whether <paramref name="task"/> has a single <c>altinn:taskExtension</c> whose elements match what
    /// <see cref="V9ProcessWriter.InsertServiceTask"/> writes for <paramref name="config"/>.
    /// </summary>
    public bool HasTaskExtension(ProcessTaskEntry task, V9ServiceTaskConfig config)
    {
        SerializationCompat.ThrowIfNull(task, nameof(task));
        SerializationCompat.ThrowIfNull(config, nameof(config));
        if (!ReferenceEquals(task.Document, _document))
        {
            throw new ArgumentException("The task is not from the document this parser reads.", nameof(task));
        }

        XmlSourceElement? found = null;
        foreach (XmlSourceElement extensions in task.Node.Children)
        {
            if (!extensions.Is(FormsProcess.BpmnNamespace, ProcessTaskParsing.ExtensionElements))
            {
                continue;
            }

            foreach (XmlSourceElement child in extensions.Children)
            {
                if (!child.Is(FormsProcess.AltinnNamespace, ProcessTaskParsing.TaskExtension))
                {
                    continue;
                }

                if (found is not null)
                {
                    return false;
                }

                found = child;
            }
        }

        return found is not null && MatchesElement(found, V9ProcessWriter.BuildTaskExtension(config));
    }

    private static bool MatchesElement(XmlSourceElement actual, XmlNewElement expected)
    {
        if (!actual.Is(expected.NamespaceUri, expected.LocalName))
        {
            return false;
        }

        int attributeCount = 0;
        foreach (XmlSourceAttribute attribute in actual.Attributes)
        {
            if (!string.Equals(attribute.NamespaceUri, XmlSource.XmlnsNamespace, StringComparison.Ordinal))
            {
                attributeCount++;
            }
        }

        if (attributeCount != expected.Attributes.Count)
        {
            return false;
        }

        foreach ((string name, string value) in expected.Attributes)
        {
            if (!string.Equals(actual.Attribute(string.Empty, name)?.Value, value, StringComparison.Ordinal))
            {
                return false;
            }
        }

        if (actual.Children.Count != expected.Children.Count)
        {
            return false;
        }

        if (expected.Children.Count == 0)
        {
            return string.Equals(actual.Text, expected.Text ?? string.Empty, StringComparison.Ordinal);
        }

        if (actual.Text.Trim().Length > 0)
        {
            return false;
        }

        for (int i = 0; i < expected.Children.Count; i++)
        {
            if (!MatchesElement(actual.Children[i], expected.Children[i]))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>An end event of the process as v9 of the app library reads it. Only the parser creates one.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V9ProcessEndEvent
{
    internal V9ProcessEndEvent(string id)
    {
        Id = id;
    }

    /// <summary>The id of the end event, which a request made after the process ended there has.</summary>
    public string Id { get; }
}

/// <summary>A task of the process as v9 of the app library reads it. Only the parser creates one.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V9ProcessTask
{
    internal V9ProcessTask(
        string id,
        string taskType,
        ProcessTaskElement element,
        string? signingPdfDataType,
        string? signeeStatesDataType,
        string? paymentReceiptDataType,
        string? pdfDataType,
        string? paymentDataType,
        bool hasAutoPdfTaskIds
    )
    {
        Id = id;
        TaskType = taskType;
        Element = element;
        SigningPdfDataType = signingPdfDataType;
        SigneeStatesDataType = signeeStatesDataType;
        PaymentReceiptDataType = paymentReceiptDataType;
        PdfDataType = pdfDataType;
        PaymentDataType = paymentDataType;
        HasAutoPdfTaskIds = hasAutoPdfTaskIds;
    }

    /// <summary>The id of the task.</summary>
    public string Id { get; }

    /// <summary>The task type, which says what the app does when the task starts and ends.</summary>
    public string TaskType { get; }

    /// <summary>The element the task is written as.</summary>
    public ProcessTaskElement Element { get; }

    /// <summary>
    /// The data type a signing task stores the PDF of what was signed in, as application/pdf, when the task ends.
    /// <c>null</c> when it names none, and for a task of another type.
    /// </summary>
    public string? SigningPdfDataType { get; }

    /// <summary>
    /// The data type a signing task keeps the state of its signees in, as application/json. <c>null</c> when it
    /// names none or names no signee provider, and for a task of another type.
    /// </summary>
    public string? SigneeStatesDataType { get; }

    /// <summary>
    /// The data type a payment task stores its receipt in, as application/pdf. <c>null</c> when it names none, and
    /// for a task of another type.
    /// </summary>
    public string? PaymentReceiptDataType { get; }

    /// <summary>
    /// The data type a PDF or subform PDF service task stores its PDFs in, as application/pdf, which is always
    /// <c>ref-data-as-pdf</c>. <c>null</c> for a task of another type.
    /// </summary>
    public string? PdfDataType { get; }

    /// <summary>
    /// The data type a payment task creates an element of, from <c>paymentConfig/paymentDataType</c>, or <c>null</c>
    /// when it names none or for a task of another type.
    /// </summary>
    public string? PaymentDataType { get; }

    /// <summary>Whether a <c>pdf</c> service task declares <c>autoPdfTaskIds</c>.</summary>
    public bool HasAutoPdfTaskIds { get; }
}

/// <summary>
/// The <c>signatureConfig</c> of a task as v9 of the app library reads it. Only the parser creates one.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V9SignatureConfig
{
    internal V9SignatureConfig(
        string? signatureDataType,
        string? signeeStatesDataType,
        bool hasSigneeProvider,
        bool runDefaultValidator,
        bool writesRunDefaultValidator
    )
    {
        SignatureDataType = signatureDataType;
        SigneeStatesDataType = signeeStatesDataType;
        HasSigneeProvider = hasSigneeProvider;
        RunDefaultValidator = runDefaultValidator;
        WritesRunDefaultValidator = writesRunDefaultValidator;
    }

    /// <summary>The data type the task keeps its signatures in, or <c>null</c> when it names none.</summary>
    public string? SignatureDataType { get; }

    /// <summary>
    /// The data type the task names for the state of its signees, or <c>null</c> when it names none. The task keeps
    /// that state only when it has a signee provider too.
    /// </summary>
    public string? SigneeStatesDataType { get; }

    /// <summary>Whether the task names a signee provider, which says who is to sign.</summary>
    public bool HasSigneeProvider { get; }

    /// <summary>
    /// Whether the signing validator runs in the task: it requires the <c>minCount</c> of the signature data type,
    /// and a signature from every signee of the signee provider. It does not run where the setting is not written.
    /// </summary>
    public bool RunDefaultValidator { get; }

    /// <summary>Whether <c>runDefaultValidator</c> is written out.</summary>
    public bool WritesRunDefaultValidator { get; }
}

/// <summary>A sequence flow of the process as v9 of the app library reads it. Only the parser creates one.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V9SequenceFlow
{
    internal V9SequenceFlow(string source, string target, string? id = null, string? conditionExpression = null)
    {
        Source = source;
        Target = target;
        Id = id;
        ConditionExpression = conditionExpression;
    }

    /// <summary>The id of the element an instance leaves by the flow.</summary>
    public string Source { get; }

    /// <summary>The id of the element the flow leads to.</summary>
    public string Target { get; }

    /// <summary>The id of the sequence flow, or <c>null</c> when none is written.</summary>
    public string? Id { get; }

    /// <summary>The text of the flow's <c>conditionExpression</c>, or <c>null</c> when it has none.</summary>
    public string? ConditionExpression { get; }
}

/// <summary>
/// An exclusive gateway of the process as v9 of the app library reads it, which leads an instance on by one of the
/// flows that leave it. Only the parser creates one.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V9ExclusiveGateway
{
    internal V9ExclusiveGateway(string id, string? defaultFlowId = null, string? connectedDataTypeId = null)
    {
        Id = id;
        DefaultFlowId = defaultFlowId;
        ConnectedDataTypeId = connectedDataTypeId;
    }

    /// <summary>The id of the gateway.</summary>
    public string Id { get; }

    /// <summary>The id of the gateway's default outgoing flow, or <c>null</c> when none is set.</summary>
    public string? DefaultFlowId { get; }

    /// <summary>
    /// The explicit <c>connectedDataTypeId</c> of the gateway's <c>gatewayExtension</c>, or <c>null</c> when none is
    /// written.
    /// </summary>
    public string? ConnectedDataTypeId { get; }
}

/// <summary>The type and configuration of a v9 service task inserted into a process.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record V9ServiceTaskConfig
{
    private V9ServiceTaskConfig() { }

    /// <summary>A <c>pdf</c> service task, optionally with <c>autoPdfTaskIds</c> naming one task.</summary>
    public sealed record Pdf(string? AutoPdfTaskId) : V9ServiceTaskConfig;

    /// <summary>An <c>eFormidling</c> service task with its <c>eFormidlingConfig</c>.</summary>
    public sealed record EFormidling(V9EFormidlingConfig Configuration) : V9ServiceTaskConfig;
}

/// <summary>The <c>eFormidlingConfig</c> of a v9 <c>eFormidling</c> service task.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V9EFormidlingConfig(
    bool DisabledEverywhere,
    ValueList<string> DisabledEnvironments,
    string? Receiver,
    string? Process,
    string? Standard,
    string? TypeVersion,
    string? Type,
    string? SecurityLevel,
    string? DpfShipmentType,
    ValueList<string> DataTypes
);
