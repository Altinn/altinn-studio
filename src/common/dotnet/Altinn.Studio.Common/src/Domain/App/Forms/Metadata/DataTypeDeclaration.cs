using System;
using System.Collections.Generic;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A forms app data type as written, including declarations that a later property overrides.
/// The app matches property names ignoring case, but uses task and data type IDs exactly as written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class DataTypeDeclaration
{
    internal DataTypeDeclaration(NanoJsonValue dataType)
    {
        IsObject = dataType.Type == NanoJsonType.Object;
        if (!IsObject)
        {
            UnresolvedIds = [(dataType.Start, dataType.End)];
            return;
        }

        NanoJsonValue id = default;
        List<(int Start, int End)>? unresolvedIds = null;
        NanoJsonValue logic = default;
        bool invalidLogic = false;
        NanoJsonValue taskIds = default;
        List<(int Start, int End)>? unresolvedLists = null;
        List<ContributorDeclaration>? contributors = null;
        TaskIdDeclaration? first = null;
        List<TaskIdDeclaration>? repeated = null;
        int previousEnd = dataType.Start + 1;
        foreach (var property in dataType.EnumerateObject())
        {
            if (property.IsPropertyNameIgnoreCase("id".AsSpan()))
            {
                if (id.Type != NanoJsonType.Undefined)
                {
                    HasDuplicateId = true;
                    (unresolvedIds ??= []).Add((id.Start, id.End));
                }
                id = property.Value;
            }
            else if (
                property.IsPropertyNameIgnoreCase(ContributorDeclaration.LegacyName.AsSpan())
                || property.IsPropertyNameIgnoreCase(ContributorDeclaration.Name.AsSpan())
            )
            {
                (contributors ??= []).Add(new ContributorDeclaration(property, previousEnd));
            }
            else if (property.IsPropertyNameIgnoreCase("allowedContentTypes".AsSpan()))
            {
                ContentTypes = new AllowedContentTypes(property, previousEnd);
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
                    (unresolvedLists ??= []).Add((taskIds.Start, taskIds.End));
                }
                taskIds = property.Value;
            }

            previousEnd = property.Value.End;
        }

        if (contributors is not null)
        {
            Contributors = [.. contributors];
        }

        HasInvalidId = id.Type is not (NanoJsonType.Undefined or NanoJsonType.String);
        Id = id.TryGetString(out var value) ? value : null;
        if (HasInvalidId)
        {
            (unresolvedIds ??= []).Add((id.Start, id.End));
        }
        if (unresolvedIds is not null)
        {
            UnresolvedIds = new ValueList<(int, int)>(unresolvedIds.ToArray());
        }
        if (logic.Type != NanoJsonType.Undefined)
        {
            AppLogic = new DataTypeAppLogic(logic, invalidLogic);
        }

        TaskIdDeclarations =
            repeated is not null ? new ValueList<TaskIdDeclaration>(repeated.ToArray())
            : first is null ? []
            : [first];
        (TaskIdsKind, TaskIds, ListedTasks) = ReadTaskIds(taskIds);
        if (TaskIdsKind is TaskIdsKind.Invalid or TaskIdsKind.InvalidArray or TaskIdsKind.ArrayWithNulls)
        {
            (unresolvedLists ??= []).Add((taskIds.Start, taskIds.End));
        }
        if (unresolvedLists is not null)
        {
            UnresolvedTaskLists = new ValueList<(int, int)>(unresolvedLists.ToArray());
        }
    }

    /// <summary>Both spellings, including repeated declarations, in source order.</summary>
    public ValueList<ContributorDeclaration> Contributors { get; }

    /// <summary>The final allowedContentTypes declaration, if present.</summary>
    public AllowedContentTypes? ContentTypes { get; }

    /// <summary>Whether this item in the data type array is an object.</summary>
    public bool IsObject { get; }

    /// <summary>The last <c>id</c>, or <c>null</c> if absent or not a string.</summary>
    public string? Id { get; }

    /// <summary>Whether the effective property is present but does not hold a string.</summary>
    public bool HasInvalidId { get; }

    /// <summary>Whether this entry declares its own <c>id</c> more than once.</summary>
    public bool HasDuplicateId { get; }

    // The final ID cannot prove that a shadowed ID, an invalid value or a malformed entry survived an edit.
    internal ValueList<(int Start, int End)> UnresolvedIds { get; }

    /// <summary>How the app creates this data type and stores its shadow fields, when specified.</summary>
    public DataTypeAppLogic? AppLogic { get; }

    /// <summary>The effective legacy <c>enablePdfCreation</c> declaration, when specified.</summary>
    public PdfCreationDeclaration? PdfCreation { get; }

    /// <summary>Every declaration of the scalar <c>taskId</c> property in file order.</summary>
    public ValueList<TaskIdDeclaration> TaskIdDeclarations { get; }

    /// <summary>The last <c>taskId</c> declaration, if present.</summary>
    public TaskIdDeclaration? TaskId =>
        TaskIdDeclarations.Count == 0 ? null : TaskIdDeclarations[TaskIdDeclarations.Count - 1];

    /// <summary>Whether this entry declares the <c>taskIds</c> property more than once.</summary>
    public bool HasDuplicateTaskIds { get; }

    /// <summary>The shape of the last <c>taskIds</c> property.</summary>
    public TaskIdsKind TaskIdsKind { get; }

    // Keep invalid or shadowed taskIds values in declaration order. Every taskId already records its own span.
    internal ValueList<(int Start, int End)> UnresolvedTaskLists { get; }

    // The process checks also need the locations of references, including null entries.
    internal ValueList<TaskIdReference>? TaskIds { get; }

    /// <summary>
    /// The strings in the last <c>taskIds</c> array in file order. Check <see cref="TaskIdsKind"/> before
    /// drawing conclusions about an empty list or editing an invalid one.
    /// </summary>
    public ValueList<string> ListedTasks { get; }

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
            else if (item.Type == NanoJsonType.Null)
            {
                items[itemCount++] = new TaskIdReference(null, item.Start, item.End);
                if (kind == TaskIdsKind.Array)
                {
                    kind = TaskIdsKind.ArrayWithNulls;
                }
            }
            else
            {
                kind = TaskIdsKind.InvalidArray;
            }
        }

        // The arrays already have their final size for a well-formed list. Each consumer needs its
        // own projection, but neither should need to traverse or copy the list on each access.
        Array.Resize(ref items, itemCount);
        Array.Resize(ref names, nameCount);
        return (kind, new ValueList<TaskIdReference>(items), new ValueList<string>(names));
    }
}

/// <summary>What the <c>taskIds</c> property holds.</summary>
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

    /// <summary>An array of strings and null references with at least one null.</summary>
    ArrayWithNulls,

    /// <summary>An array with an item other than a string or null.</summary>
    InvalidArray,
}

internal readonly record struct TaskIdReference(string? Value, int Start, int End);
