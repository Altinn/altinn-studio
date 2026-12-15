using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Parses the tasks of a <see cref="FormsProcessDocument"/> as v7 of the app library read them. It read the task type
/// from an attribute of the task, which no later version reads. A process that was moved to v8 by hand can still
/// have it, and it then says what the task was.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V7ProcessParser
{
    // The namespace v7 had its attributes in. v8 and v9 still read altinn:flowtype of sequence flows in it.
    private const string Namespace = "http://altinn.no";

    private readonly FormsProcessDocument _document;

    /// <summary>A parser of the tasks of a document.</summary>
    public V7ProcessParser(FormsProcessDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        _document = document;
    }

    /// <summary>The task type v7 read for a task, or <c>null</c> when the task has none.</summary>
    public string? TaskType(ProcessTaskEntry task)
    {
        SerializationCompat.ThrowIfNull(task, nameof(task));
        if (!ReferenceEquals(task.Document, _document))
        {
            throw new ArgumentException("The task is not from the document this parser reads.", nameof(task));
        }

        string? type = task.Node.Attribute(Namespace, "tasktype")?.Value.Trim();
        return string.IsNullOrEmpty(type) ? null : type;
    }
}
