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
sealed partial class DataTypeBinding
{
    internal DataTypeBinding(NanoJsonValue dataType)
    {
        IsObject = dataType.Type == NanoJsonType.Object;
        if (!IsObject)
        {
            return;
        }

        NanoJsonValue id = default;
        NanoJsonValue logic = default;
        bool invalidLogic = false;
        NanoJsonValue taskIds = default;
        List<(int Start, int End)>? unresolved = null;
        TaskIdDeclaration? first = null;
        List<TaskIdDeclaration>? repeated = null;
        int previousEnd = dataType.Start + 1;
        foreach (var property in dataType.EnumerateObject())
        {
            if (property.IsPropertyNameIgnoreCase("id".AsSpan()))
            {
                HasDuplicateId = id.Type != NanoJsonType.Undefined;
                id = property.Value;
            }
            else if (property.IsPropertyNameIgnoreCase("appLogic".AsSpan()))
            {
                invalidLogic = logic.Type != NanoJsonType.Undefined;
                logic = property.Value;
            }
            else if (property.IsPropertyNameIgnoreCase("enablePdfCreation".AsSpan()))
            {
                PdfCreation = new PdfCreationDeclaration(property, previousEnd, PdfCreation is not null);
            }
            else if (property.IsPropertyNameIgnoreCase("taskId".AsSpan()))
            {
                var declaration = new TaskIdDeclaration(property, previousEnd);
                if (declaration.Kind == TaskIdKind.Invalid)
                {
                    (unresolved ??= []).Add((declaration.ValueStart, declaration.End));
                }
                if (first is null)
                {
                    first = declaration;
                }
                else
                {
                    (repeated ??= [first]).Add(declaration);
                }
            }
            else if (property.IsPropertyNameIgnoreCase("taskIds".AsSpan()))
            {
                if (taskIds.Type != NanoJsonType.Undefined)
                {
                    HasDuplicateTaskIds = true;
                    (unresolved ??= []).Add((taskIds.Start, taskIds.End));
                }
                taskIds = property.Value;
            }

            previousEnd = property.Value.End;
        }

        HasInvalidId = id.Type is not (NanoJsonType.Undefined or NanoJsonType.String);
        Id = id.TryGetString(out var value) ? value : null;
        if (logic.Type != NanoJsonType.Undefined)
        {
            AppLogic = new DataTypeAppLogic(logic, invalidLogic);
        }

        TaskIdDeclarations =
            repeated is not null ? new ValueList<TaskIdDeclaration>(repeated.ToArray())
            : first is null ? []
            : [first];
        (TaskIdsKind, TaskIds, ListedTasks) = ReadTaskIds(taskIds);
        if (TaskIdsKind is TaskIdsKind.Invalid or TaskIdsKind.InvalidArray)
        {
            (unresolved ??= []).Add((taskIds.Start, taskIds.End));
        }
        if (unresolved is not null)
        {
            UnresolvedTaskValues = new ValueList<(int, int)>(unresolved.ToArray());
        }
        BoundTasks = TaskIdsKind == TaskIdsKind.Missing && TaskId?.Value is { Length: > 0 } task ? [task] : ListedTasks;
    }

    /// <summary>Whether this item in the data type array is an object.</summary>
    public bool IsObject { get; }

    /// <summary>The last <c>id</c>, or <c>null</c> if absent or not a string.</summary>
    public string? Id { get; }

    /// <summary>Whether the effective property is present but does not hold a string.</summary>
    public bool HasInvalidId { get; }

    /// <summary>Whether this entry declares its own <c>id</c> more than once.</summary>
    public bool HasDuplicateId { get; }

    /// <summary>How the app creates this data type and stores its shadow fields, when specified.</summary>
    public DataTypeAppLogic? AppLogic { get; }

    /// <summary>The effective legacy <c>enablePdfCreation</c> declaration, when specified.</summary>
    public PdfCreationDeclaration? PdfCreation { get; }

    /// <summary>Every declaration of the v8 <c>taskId</c> property in file order.</summary>
    public ValueList<TaskIdDeclaration> TaskIdDeclarations { get; }

    /// <summary>The effective v8 <c>taskId</c> declaration, if present.</summary>
    public TaskIdDeclaration? TaskId =>
        TaskIdDeclarations.Count == 0 ? null : TaskIdDeclarations[TaskIdDeclarations.Count - 1];

    /// <summary>Whether this entry declares the v9 <c>taskIds</c> property more than once.</summary>
    public bool HasDuplicateTaskIds { get; }

    /// <summary>The shape of the last <c>taskIds</c> property.</summary>
    public TaskIdsKind TaskIdsKind { get; }

    // An invalid value or a shadowed list cannot be reconstructed from the effective task names.
    // Retain just its location so a later edit can still be checked against the author's input.
    internal ValueList<(int Start, int End)> UnresolvedTaskValues { get; }

    // The process checks also need the locations of references, including null entries.
    internal ValueList<TaskIdReference>? TaskIds { get; }

    /// <summary>
    /// The strings in the v9 <c>taskIds</c> array in file order. Check <see cref="TaskIdsKind"/> before
    /// drawing conclusions about an empty list or editing an invalid one.
    /// </summary>
    public ValueList<string> ListedTasks { get; }

    /// <summary>
    /// The tasks named during a transition from v8 to v9. An explicit <c>taskIds</c> takes precedence.
    /// Without it the nonempty scalar names the one task to preserve.
    /// </summary>
    public ValueList<string> BoundTasks { get; }

    /// <summary>Checks the effective v8 declaration against the v9 rules, which ignore <c>taskId</c>.</summary>
    public TaskIdFinding? CheckV9() =>
        Id is { } id && TaskId is { Value: { Length: > 0 } task } property
            ? new TaskIdFinding(id, task, property.ValueStart, property.End, TaskIds.HasValue)
            : null;

    private static (TaskIdsKind Kind, ValueList<TaskIdReference>? Items, ValueList<string> Names) ReadTaskIds(
        NanoJsonValue value
    )
    {
        if (value.Type != NanoJsonType.Array)
        {
            return value.Type switch
            {
                NanoJsonType.Undefined => (TaskIdsKind.Missing, null, []),
                NanoJsonType.Null => (TaskIdsKind.Null, null, []),
                _ => (TaskIdsKind.Invalid, null, []),
            };
        }

        var kind = TaskIdsKind.Array;
        var items = new TaskIdReference[value.Count];
        var names = new string[value.Count];
        var itemCount = 0;
        var nameCount = 0;
        foreach (var item in value.EnumerateArray())
        {
            if (item.TryGetString(out var task))
            {
                items[itemCount++] = new TaskIdReference(task, item.Start, item.End);
                names[nameCount++] = task;
            }
            else
            {
                kind = TaskIdsKind.InvalidArray;
                // The app deserializes null as an entry that can never match a task. Other kinds fail
                // deserialization, so process diagnostics cannot treat them as task references.
                if (item.Type == NanoJsonType.Null)
                {
                    items[itemCount++] = new TaskIdReference(null, item.Start, item.End);
                }
            }
        }

        // The arrays already have their final size for a well-formed list. Each consumer needs its
        // own projection, but neither should need to traverse or copy the list on each access.
        Array.Resize(ref items, itemCount);
        Array.Resize(ref names, nameCount);
        return (kind, new ValueList<TaskIdReference>(items), new ValueList<string>(names));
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
