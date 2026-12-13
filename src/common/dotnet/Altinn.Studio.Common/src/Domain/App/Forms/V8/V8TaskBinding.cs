namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The single task a v8 forms app reads from a data type. A list written during an upgrade
/// cannot change the meaning of the scalar to a v8 reader.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
readonly record struct V8TaskBinding
{
    /// <summary>Interprets a declaration without reading the document again.</summary>
    public V8TaskBinding(DataTypeDeclaration dataType)
    {
        IsReadable = dataType.IsObject && dataType.TaskId?.Kind != TaskIdKind.Invalid;
        TaskId = dataType.TaskId?.Value is { Length: > 0 } task ? task : null;
    }

    /// <summary>Whether the final scalar declaration can be interpreted without coercion.</summary>
    public bool IsReadable { get; }

    /// <summary>The task named by the last scalar, or null for an empty, missing or unreadable binding.</summary>
    public string? TaskId { get; }
}
