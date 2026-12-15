using System;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Parses what a v8 app reads from an application metadata file. A data type either parses into a valid
/// <see cref="V8DataType"/> or gives the problem that keeps it from being one, so one bad data type does not keep the
/// others from being read.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V8ApplicationMetadataParser
{
    internal const string TaskIdName = "taskId";
    internal const string AllowedContributorsName = "allowedContributers";
    internal const string AppLogicName = "appLogic";
    internal const string ClassRefName = "classRef";

    private readonly FormsApplicationMetadataDocument _document;

    /// <summary>Parses from a document.</summary>
    public V8ApplicationMetadataParser(FormsApplicationMetadataDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        _document = document;
    }

    /// <summary>Parses one data type as a v8 app reads it.</summary>
    public bool TryParse(
        DataTypeEntry dataType,
        [NotNullWhen(true)] out V8DataType? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(dataType, nameof(dataType));
        if (!ReferenceEquals(dataType.Document, _document))
        {
            throw new ArgumentException("The data type is not from the document this parser reads.", nameof(dataType));
        }

        value = null;
        if (!DataTypeParsing.TryParseId(dataType, out string? id, out problem))
        {
            return false;
        }

        if (
            !AppFileJson.TryReadString(
                dataType.Node,
                TaskIdName,
                out string? taskId,
                out AppFileProblemKind wrong,
                out NanoJsonValue at
            )
        )
        {
            problem = DataTypeParsing.Problem(dataType, wrong, TaskIdName, at);
            return false;
        }

        if (
            !DataTypeParsing.TryParseStrings(
                dataType,
                AllowedContributorsName,
                out ValueList<string>? contributors,
                out problem
            )
        )
        {
            return false;
        }

        if (!TryReadClassRef(dataType, out string? classRef, out problem))
        {
            return false;
        }

        // An empty task is no task.
        value = new V8DataType(id, taskId is { Length: > 0 } ? taskId : null, contributors, classRef);
        return true;
    }

    // The class of the data model, which a data type with form data names in its app logic.
    private static bool TryReadClassRef(
        DataTypeEntry dataType,
        out string? classRef,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        classRef = null;
        problem = null;
        int count = AppFileJson.Find(dataType.Node, AppLogicName, out NanoJsonProperty logic);
        if (count > 1)
        {
            problem = DataTypeParsing.Problem(dataType, AppFileProblemKind.Repeated, AppLogicName, logic.Value);
            return false;
        }

        if (count == 0 || logic.Value.Type == NanoJsonType.Null)
        {
            return true;
        }

        if (logic.Value.Type != NanoJsonType.Object)
        {
            problem = DataTypeParsing.Problem(dataType, AppFileProblemKind.WrongType, AppLogicName, logic.Value);
            return false;
        }

        if (
            !AppFileJson.TryReadString(
                logic.Value,
                ClassRefName,
                out classRef,
                out AppFileProblemKind wrong,
                out NanoJsonValue at
            )
        )
        {
            problem = DataTypeParsing.Problem(dataType, wrong, AppLogicName + "/" + ClassRefName, at);
            return false;
        }

        if (classRef is { Length: 0 })
        {
            classRef = null;
        }

        return true;
    }
}

/// <summary>A data type of a v8 app: valid, as <see cref="V8ApplicationMetadataParser"/> gave it.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8DataType
{
    internal V8DataType(string id, string? taskId, ValueList<string>? allowedContributors, string? classRef)
    {
        Id = id;
        ClassRef = classRef;
        TaskId = taskId;
        AllowedContributors = allowedContributors;
    }

    /// <summary>The ID, which is never empty. IDs are case-sensitive.</summary>
    public string Id { get; }

    /// <summary>
    /// The one task the data type belongs to, or <c>null</c> when it belongs to none. A v8 app reads an empty
    /// <c>taskId</c> as none, and does not read <c>taskIds</c>.
    /// </summary>
    public string? TaskId { get; }

    /// <summary>
    /// Who may add and change data elements of the type, as written under the misspelled <c>allowedContributers</c>,
    /// or <c>null</c> when no list is written there. An empty list, like none, lets anyone. From 8.6, a v8 app reads
    /// <c>allowedContributors</c> when this list is empty or not written, as v9 does.
    /// </summary>
    public ValueList<string>? AllowedContributors { get; }

    /// <summary>
    /// The full name of the class of the data model, for a data type of form data, or <c>null</c> for one that has
    /// none.
    /// </summary>
    public string? ClassRef { get; }
}
