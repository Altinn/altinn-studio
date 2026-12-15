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

        value = ProcessTaskParsing.TryParse(task, out string? id, out string? taskType, out problem)
            ? new V8ProcessTask(id, taskType, task.Element)
            : null;
        return value is not null;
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
    internal V8ProcessTask(string id, string? taskType, ProcessTaskElement element)
    {
        Id = id;
        TaskType = taskType;
        Element = element;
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
}
