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
        var tasks = new List<ProcessTaskEntry>();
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

            foreach (XmlSourceElement child in process?.Children ?? [])
            {
                ProcessTaskElement? element =
                    child.Is(FormsProcess.BpmnNamespace, "task") ? ProcessTaskElement.Task
                    : child.Is(FormsProcess.BpmnNamespace, "serviceTask") ? ProcessTaskElement.ServiceTask
                    : null;
                if (element is { } kind)
                {
                    tasks.Add(new ProcessTaskEntry(this, child, kind, tasks.Count, Range(child)));
                }
            }
        }

        Tasks = [.. tasks];
        Problems = [.. problems];
    }

    /// <summary>The text of the file.</summary>
    public TextContent Content { get; }

    /// <summary>
    /// The tasks of the process, each a place to read from and to write to, in the order they are written. Empty when
    /// <see cref="Problems"/> says why the process could not be found.
    /// </summary>
    public ValueList<ProcessTaskEntry> Tasks { get; }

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
    )
    {
        if (TextContent.TryDecode(utf8, out TextContent? content))
        {
            return TryParse(content, out document, out error);
        }

        document = null;
        error = new AppFileError.NotUtf8();
        return false;
    }

    /// <summary>Parses the text of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        TextContent content,
        [NotNullWhen(true)] out FormsProcessDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        SerializationCompat.ThrowIfNull(content, nameof(content));
        if (XmlSource.TryRead(content.Value, out XmlSource? xml, out XmlReadError problem))
        {
            document = new FormsProcessDocument(content, xml);
            error = null;
            return true;
        }

        document = null;
        error = new AppFileError.NotXml(new TextPosition(problem.Line, problem.Column), problem.Message);
        return false;
    }

    /// <summary>Starts a set of changes to the file, for one or more writers.</summary>
    public AppFileEdit Edit() => new(this, Content, _xml);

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
