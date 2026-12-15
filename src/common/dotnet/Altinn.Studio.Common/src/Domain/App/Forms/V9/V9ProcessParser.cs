using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Parses the tasks of a <see cref="FormsProcessDocument"/> as v9 of the app library reads them. A task either parses
/// into a valid <see cref="V9ProcessTask"/> or gives an <see cref="AppFileProblem"/>, and one that does not parse does
/// not keep the others from being parsed. v9 does not start an app with a task that does not parse.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V9ProcessParser
{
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

        value = new V9ProcessTask(id, taskType, task.Element);
        return true;
    }
}

/// <summary>A task of the process as v9 of the app library reads it. Only the parser creates one.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V9ProcessTask
{
    internal V9ProcessTask(string id, string taskType, ProcessTaskElement element)
    {
        Id = id;
        TaskType = taskType;
        Element = element;
    }

    /// <summary>The id of the task.</summary>
    public string Id { get; }

    /// <summary>The task type, which says what the app does when the task starts and ends.</summary>
    public string TaskType { get; }

    /// <summary>The element the task is written as.</summary>
    public ProcessTaskElement Element { get; }
}
