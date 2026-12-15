using System;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Parses what a v9 app reads from an application metadata file. A data type either parses into a valid
/// <see cref="V9DataType"/> or gives the problem that keeps it from being one, so one bad data type does not keep the
/// others from being read.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V9ApplicationMetadataParser
{
    internal const string TaskIdsName = "taskIds";

    private readonly FormsApplicationMetadataDocument _document;

    /// <summary>Parses from a document.</summary>
    public V9ApplicationMetadataParser(FormsApplicationMetadataDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        _document = document;
    }

    /// <summary>Parses one data type as a v9 app reads it.</summary>
    public bool TryParse(
        DataTypeEntry dataType,
        [NotNullWhen(true)] out V9DataType? value,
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

        ValueList<string>? taskIds = null;
        int count = AppFileJson.Find(dataType.Node, TaskIdsName, out NanoJsonProperty property);
        if (count > 1)
        {
            problem = DataTypeParsing.Problem(dataType, AppFileProblemKind.Repeated, TaskIdsName, property.Value);
            return false;
        }

        if (count == 1 && property.Value.Type != NanoJsonType.Null)
        {
            if (property.Value.Type != NanoJsonType.Array)
            {
                problem = DataTypeParsing.Problem(dataType, AppFileProblemKind.WrongType, TaskIdsName, property.Value);
                return false;
            }

            var tasks = new string[property.Value.Count];
            int index = 0;
            foreach (NanoJsonValue item in property.Value.EnumerateArray())
            {
                if (!item.TryGetString(out string task))
                {
                    problem = DataTypeParsing.Problem(
                        dataType,
                        AppFileProblemKind.WrongType,
                        TaskIdsName + "/" + index,
                        item
                    );
                    return false;
                }

                tasks[index++] = task;
            }

            taskIds = new ValueList<string>(tasks);
        }

        value = new V9DataType(id, taskIds);
        return true;
    }
}

/// <summary>A data type of a v9 app: valid, as <see cref="V9ApplicationMetadataParser"/> gave it.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V9DataType
{
    internal V9DataType(string id, ValueList<string>? taskIds)
    {
        Id = id;
        TaskIds = taskIds;
    }

    /// <summary>The ID, which is never empty. IDs are case-sensitive.</summary>
    public string Id { get; }

    /// <summary>
    /// The tasks the data type belongs to, or <c>null</c> when no list is written. A v9 app does not read
    /// <c>taskId</c>.
    /// </summary>
    public ValueList<string>? TaskIds { get; }
}
