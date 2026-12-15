using System;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Parses the tasks of a <see cref="FormsProcessDocument"/> as v8 of the app library reads them. A task either parses
/// into a valid <see cref="V8ProcessTask"/> or gives an <see cref="AppFileProblem"/>, and one that does not parse does
/// not keep the others from being parsed.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V8ProcessParser
{
    private const string EFormidling = "eFormidling";

    private readonly FormsProcessDocument _document;

    /// <summary>A parser of the tasks of a document.</summary>
    public V8ProcessParser(FormsProcessDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        _document = document;
    }

    /// <summary>Parses one task, or says what is wrong with it and where.</summary>
    public bool TryParse(
        ProcessTaskEntry task,
        [NotNullWhen(true)] out V8ProcessTask? value,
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
            !ProcessTaskParsing.TryParse(task, out string? id, out string? taskType, out problem)
            || !TryParseDisabledEverywhere(task, taskType, out bool disabledEverywhere, out problem)
        )
        {
            return false;
        }

        value = new V8ProcessTask(id, taskType, task.Element, disabledEverywhere);
        return true;
    }

    // An eFormidling task is disabled in an environment by the disabled element for that environment, or else by the
    // one for none. v8 fails the task in an environment whose element is neither empty, true nor false.
    private static bool TryParseDisabledEverywhere(
        ProcessTaskEntry task,
        string? taskType,
        out bool disabledEverywhere,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        disabledEverywhere = false;
        problem = null;
        XmlSourceElement? configuration =
            taskType == EFormidling
                ? task
                    .Node.Child(FormsProcess.BpmnNamespace, ProcessTaskParsing.ExtensionElements)
                    ?.Child(FormsProcess.AltinnNamespace, ProcessTaskParsing.TaskExtension)
                    ?.Child(FormsProcess.AltinnNamespace, "eFormidlingConfig")
                : null;
        bool? everywhere = null;
        bool inEachEnvironment = true;
        foreach (XmlSourceElement element in configuration?.Children ?? [])
        {
            if (!element.Is(FormsProcess.AltinnNamespace, "disabled"))
            {
                continue;
            }

            string text = element.Text.Trim();
            bool disabled = false;
            if (text.Length > 0 && !bool.TryParse(text, out disabled))
            {
                problem = new AppFileProblem(
                    AppFileProblemKind.WrongType,
                    ProcessTaskParsing.Path(task) + "/eFormidlingConfig/disabled",
                    task.Document.Range(element)
                );
                return false;
            }

            string? environment = element.Attribute(string.Empty, "env")?.Value;
            if (environment is null || environment.Trim().Length == 0)
            {
                everywhere = disabled;
            }
            else
            {
                inEachEnvironment &= disabled;
            }
        }

        disabledEverywhere = everywhere == true && inEachEnvironment;
        return true;
    }
}

/// <summary>A task of the process as v8 of the app library reads it. Only the parser creates one.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8ProcessTask
{
    internal V8ProcessTask(string id, string? taskType, ProcessTaskElement element, bool disabledEverywhere)
    {
        Id = id;
        TaskType = taskType;
        Element = element;
        DisabledEverywhere = disabledEverywhere;
    }

    /// <summary>The id of the task.</summary>
    public string Id { get; }

    /// <summary>
    /// The task type, or <c>null</c> when the task is given none. v8 runs such a task and does nothing when it starts
    /// or ends.
    /// </summary>
    public string? TaskType { get; }

    /// <summary>The element the task is written as. v8 reads either as the same task.</summary>
    public ProcessTaskElement Element { get; }

    /// <summary>
    /// Whether an eFormidling task is disabled in every environment, so that it sends nothing: it is disabled for no
    /// environment in particular, and in each environment it names. <c>false</c> for a task of another type.
    /// </summary>
    public bool DisabledEverywhere { get; }
}
