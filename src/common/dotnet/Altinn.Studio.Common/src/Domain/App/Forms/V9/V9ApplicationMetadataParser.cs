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
    internal const string AllowedContributorsName = "allowedContributors";
    internal const string AllowedContentTypesName = "allowedContentTypes";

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

        if (
            !DataTypeParsing.TryParseStrings(dataType, TaskIdsName, out ValueList<string>? taskIds, out problem)
            || !DataTypeParsing.TryParseStrings(
                dataType,
                AllowedContributorsName,
                out ValueList<string>? contributors,
                out problem
            )
            // v9 still reads the list v8 reads, so it has to be one.
            || !DataTypeParsing.TryParseStrings(
                dataType,
                V8ApplicationMetadataParser.AllowedContributorsName,
                out _,
                out problem
            )
            || !DataTypeParsing.TryParseStrings(
                dataType,
                AllowedContentTypesName,
                out ValueList<string>? contentTypes,
                out problem
            )
        )
        {
            return false;
        }

        value = new V9DataType(id, taskIds, contributors, contentTypes);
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
    internal V9DataType(
        string id,
        ValueList<string>? taskIds,
        ValueList<string>? allowedContributors,
        ValueList<string>? allowedContentTypes
    )
    {
        Id = id;
        TaskIds = taskIds;
        AllowedContributors = allowedContributors;
        AllowedContentTypes = allowedContentTypes;
    }

    /// <summary>The ID, which is never empty. IDs are case-sensitive.</summary>
    public string Id { get; }

    /// <summary>
    /// The tasks the data type belongs to, or <c>null</c> when no list is written. A v9 app does not read
    /// <c>taskId</c>.
    /// </summary>
    public ValueList<string>? TaskIds { get; }

    /// <summary>
    /// Who may add and change data elements of the type, as written under <c>allowedContributors</c>, or <c>null</c>
    /// when no list is written there. A v9 app still reads the list a v8 app reads (see
    /// <see cref="V8DataType.AllowedContributors"/>), and uses that one in place of this one when it lists anyone.
    /// An empty list, like none, lets anyone.
    /// </summary>
    public ValueList<string>? AllowedContributors { get; }

    /// <summary>
    /// The content types a data element of the type may have, or <c>null</c> when no list is written. A v9 app
    /// compares them exactly as written, and refuses to store a file the app itself makes when a nonempty list does
    /// not have its content type. An empty list, like none, allows any.
    /// </summary>
    public ValueList<string>? AllowedContentTypes { get; }
}
