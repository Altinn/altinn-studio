namespace Altinn.Studio.Common.Domain.App;

/// <summary>A nonempty v8 task binding that v9 ignores. Both checks point to the scalar value.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V9TaskIdFinding
{
    /// <summary>
    /// Reports the last nonempty scalar when it is the effective declaration on a named data type.
    /// The warning for a coexisting array applies even to an empty or partly unreadable array.
    /// </summary>
    public static V9TaskIdFinding? Check(DataTypeDeclaration dataType) =>
        dataType.Id is { } id && dataType.TaskId is { Value: { Length: > 0 } task } property
            ? new V9TaskIdFinding(
                id,
                task,
                property.ValueStart,
                property.End,
                dataType.TaskIdsKind is TaskIdsKind.Array or TaskIdsKind.ArrayWithNulls or TaskIdsKind.InvalidArray
            )
            : null;

    private V9TaskIdFinding(string dataTypeId, string taskId, int start, int end, bool hasTaskIds)
    {
        DataTypeId = dataTypeId;
        TaskId = taskId;
        Start = start;
        End = end;
        HasTaskIds = hasTaskIds;
    }

    /// <summary>The data type declaring the obsolete property.</summary>
    public string DataTypeId { get; }

    /// <summary>The task the scalar names.</summary>
    public string TaskId { get; }

    /// <summary>The UTF-16 offset of the value's opening quote.</summary>
    public int Start { get; }

    /// <summary>The UTF-16 offset after the value's closing quote.</summary>
    public int End { get; }

    /// <summary>Whether the data type also declares an array for v9.</summary>
    public bool HasTaskIds { get; }

    /// <summary>The app diagnostic ID for this check.</summary>
    public string Code => HasTaskIds ? "ALTINNAPP0604" : "ALTINNAPP0603";
}
