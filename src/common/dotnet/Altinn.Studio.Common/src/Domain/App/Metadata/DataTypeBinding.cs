using System;
using System.Collections.Generic;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A data type's task bindings as written, including declarations that a later property overrides.
/// The app matches property names ignoring case, but uses task and data type IDs exactly as written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class DataTypeBinding
{
    internal DataTypeBinding(NanoJsonValue dataType)
    {
        IsObject = dataType.Type == NanoJsonType.Object;
        if (!IsObject)
        {
            return;
        }

        NanoJsonValue id = default;
        NanoJsonValue taskIds = default;
        List<TaskIdDeclaration>? declarations = null;
        int previousEnd = dataType.Start + 1;
        foreach (var property in dataType.EnumerateObject())
        {
            if (property.IsPropertyNameIgnoreCase("id".AsSpan()))
            {
                HasDuplicateId = id.Type != NanoJsonType.Undefined;
                id = property.Value;
            }
            else if (property.IsPropertyNameIgnoreCase("taskId".AsSpan()))
            {
                (declarations ??= []).Add(new TaskIdDeclaration(property, previousEnd));
            }
            else if (property.IsPropertyNameIgnoreCase("taskIds".AsSpan()))
            {
                HasDuplicateTaskIds = taskIds.Type != NanoJsonType.Undefined;
                taskIds = property.Value;
            }

            previousEnd = property.Value.End;
        }

        Id = id.TryGetString(out var value) ? value : null;
        TaskIdDeclarations = declarations is null ? [] : new ValueList<TaskIdDeclaration>(declarations.ToArray());
        (TaskIdsKind, TaskIds) = ReadTaskIds(taskIds);
    }

    /// <summary>Whether this item in the data type array is an object.</summary>
    public bool IsObject { get; }

    /// <summary>The last <c>id</c>, or <c>null</c> if absent or not a string.</summary>
    public string? Id { get; }

    /// <summary>Whether this entry declares its own <c>id</c> more than once.</summary>
    public bool HasDuplicateId { get; }

    /// <summary>Every declaration of the v8 <c>taskId</c> property in file order.</summary>
    public ValueList<TaskIdDeclaration> TaskIdDeclarations { get; }

    /// <summary>The effective v8 <c>taskId</c> declaration, if present.</summary>
    public TaskIdDeclaration? TaskId =>
        TaskIdDeclarations.Count == 0 ? null : TaskIdDeclarations[TaskIdDeclarations.Count - 1];

    /// <summary>Whether this entry declares the v9 <c>taskIds</c> property more than once.</summary>
    public bool HasDuplicateTaskIds { get; }

    /// <summary>The shape of the last <c>taskIds</c> property.</summary>
    public TaskIdsKind TaskIdsKind { get; }

    // The process checks also need the locations of references, including null entries.
    internal ValueList<TaskIdReference>? TaskIds { get; }

    /// <summary>
    /// The strings in the v9 <c>taskIds</c> array in file order. Check <see cref="TaskIdsKind"/> before
    /// drawing conclusions about an empty list or editing an invalid one.
    /// </summary>
    public ValueList<string> ListedTasks
    {
        get
        {
            if (TaskIds is not { Count: > 0 } entries)
            {
                return [];
            }

            var tasks = new List<string>(entries.Count);
            foreach (var entry in entries)
            {
                if (entry.Value is { } task)
                {
                    tasks.Add(task);
                }
            }

            return new ValueList<string>(tasks.ToArray());
        }
    }

    /// <summary>
    /// The tasks named during a transition from v8 to v9. An explicit <c>taskIds</c> takes precedence.
    /// Without it the nonempty scalar names the one task to preserve.
    /// </summary>
    public ValueList<string> BoundTasks =>
        TaskIdsKind == TaskIdsKind.Missing && TaskId?.Value is { Length: > 0 } task ? [task] : ListedTasks;

    /// <summary>Checks the effective v8 declaration against the v9 rules, which ignore <c>taskId</c>.</summary>
    public TaskIdFinding? CheckV9() =>
        Id is { } id && TaskId is { Value: { Length: > 0 } task } property
            ? new TaskIdFinding(id, task, property.ValueStart, property.End, TaskIds.HasValue)
            : null;

    /// <summary>Reads one data type in isolation. Returns <c>null</c> unless its text is a JSON object.</summary>
    public static DataTypeBinding? Parse(string text)
    {
        using var reader = AppFileJson.CreateReader();
        return reader.TryRead(text, out var item, out _) && item.Type == NanoJsonType.Object
            ? new DataTypeBinding(item)
            : null;
    }

    private static (TaskIdsKind Kind, ValueList<TaskIdReference>? Items) ReadTaskIds(NanoJsonValue value)
    {
        if (value.Type != NanoJsonType.Array)
        {
            return value.Type switch
            {
                NanoJsonType.Undefined => (TaskIdsKind.Missing, null),
                NanoJsonType.Null => (TaskIdsKind.Null, null),
                _ => (TaskIdsKind.Invalid, null),
            };
        }

        var kind = TaskIdsKind.Array;
        var items = new List<TaskIdReference>(value.Count);
        foreach (var item in value.EnumerateArray())
        {
            if (item.TryGetString(out var task))
            {
                items.Add(new TaskIdReference(task, item.Start, item.End));
            }
            else
            {
                kind = TaskIdsKind.InvalidArray;
                // The app deserializes null as an entry that can never match a task. Other kinds fail
                // deserialization, so process diagnostics cannot treat them as task references.
                if (item.Type == NanoJsonType.Null)
                {
                    items.Add(new TaskIdReference(null, item.Start, item.End));
                }
            }
        }

        return (kind, new ValueList<TaskIdReference>(items.ToArray()));
    }
}

/// <summary>What the v9 <c>taskIds</c> property holds.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum TaskIdsKind
{
    /// <summary>No property.</summary>
    Missing,

    /// <summary>An explicit JSON null.</summary>
    Null,

    /// <summary>A value other than an array or null.</summary>
    Invalid,

    /// <summary>An array of strings, possibly empty.</summary>
    Array,

    /// <summary>An array with at least one non-string item, including a null reference.</summary>
    InvalidArray,
}

internal readonly record struct TaskIdReference(string? Value, int Start, int End);
