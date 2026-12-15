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

        string? taskId = null;
        int count = AppFileJson.Find(dataType.Node, TaskIdName, out NanoJsonProperty property);
        if (count > 1)
        {
            problem = DataTypeParsing.Problem(dataType, AppFileProblemKind.Repeated, TaskIdName, property.Value);
            return false;
        }

        if (count == 1 && property.Value.Type != NanoJsonType.Null)
        {
            if (!property.Value.TryGetString(out string text))
            {
                problem = DataTypeParsing.Problem(dataType, AppFileProblemKind.WrongType, TaskIdName, property.Value);
                return false;
            }

            taskId = text.Length == 0 ? null : text;
        }

        value = new V8DataType(id, taskId);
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
    internal V8DataType(string id, string? taskId)
    {
        Id = id;
        TaskId = taskId;
    }

    /// <summary>The ID, which is never empty. IDs are case-sensitive.</summary>
    public string Id { get; }

    /// <summary>
    /// The one task the data type belongs to, or <c>null</c> when it belongs to none. A v8 app reads an empty
    /// <c>taskId</c> as none, and does not read <c>taskIds</c>.
    /// </summary>
    public string? TaskId { get; }
}
