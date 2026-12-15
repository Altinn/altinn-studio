namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The task list a v9 forms app reads from a data type. The scalar <c>taskId</c> has no effect,
/// including when <c>taskIds</c> is absent.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
readonly record struct V9TaskBinding
{
    /// <summary>Interprets a declaration without reading the document again.</summary>
    public V9TaskBinding(DataTypeDeclaration dataType)
    {
        IsReadable = dataType.IsObject && dataType.TaskIdsKind is not (TaskIdsKind.Invalid or TaskIdsKind.InvalidArray);
        if (IsReadable)
        {
            TaskIds = dataType.ListedTasks;
            IsTaskBound = dataType.ListedTasks.Count > 0 || dataType.TaskIdsKind == TaskIdsKind.ArrayWithNulls;
        }
    }

    /// <summary>Whether the final list can be deserialized, independently of other properties on the data type.</summary>
    public bool IsReadable { get; }

    /// <summary>
    /// Whether the app restricts this data type to a nonempty list. A null entry counts toward
    /// its length even though it cannot name a task.
    /// </summary>
    public bool IsTaskBound { get; }

    /// <summary>The task names in order. An unreadable list supplies no bindings.</summary>
    public ValueList<string> TaskIds { get; }

    /// <summary>Whether the given task belongs to the readable list. Task IDs are case-sensitive.</summary>
    public bool IsBoundTo(string? taskId)
    {
        if (taskId is null)
        {
            return false;
        }
        for (int i = 0; i < TaskIds.Count; i++)
        {
            if (TaskIds[i] == taskId)
            {
                return true;
            }
        }
        return false;
    }
}
