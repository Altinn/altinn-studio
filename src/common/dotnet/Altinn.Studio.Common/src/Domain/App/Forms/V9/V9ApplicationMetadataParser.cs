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
    internal const string IdName = "id";
    internal const string AutoDeleteOnProcessEndName = "autoDeleteOnProcessEnd";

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

    /// <summary>Parses what a v9 app reads of itself as a whole, or says what is wrong with it and where.</summary>
    public bool TryParseApplication(
        [NotNullWhen(true)] out V9Application? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        value = null;
        NanoJsonValue root = _document.Root;
        if (
            !AppFileJson.TryReadString(root, IdName, out string? id, out AppFileProblemKind wrong, out NanoJsonValue at)
        )
        {
            problem = new AppFileProblem(wrong, "/" + IdName, _document.Range(at));
            return false;
        }

        // A v9 app does not start without an id that is its org and its name.
        if (id is null || !AppIdentifier.TryParse(id, out AppIdentifier identifier))
        {
            problem = id is null
                ? new AppFileProblem(AppFileProblemKind.Missing, "/" + IdName, _document.Range(root))
                : new AppFileProblem(AppFileProblemKind.WrongType, "/" + IdName, _document.Range(at));
            return false;
        }

        bool autoDelete = false;
        int count = AppFileJson.Find(root, AutoDeleteOnProcessEndName, out NanoJsonProperty property);
        if (count > 1)
        {
            problem = Problem(AppFileProblemKind.Repeated, property.Value);
            return false;
        }

        if (count == 1 && property.Value.Type != NanoJsonType.Null && !property.Value.TryGetBool(out autoDelete))
        {
            problem = Problem(AppFileProblemKind.WrongType, property.Value);
            return false;
        }

        value = new V9Application(identifier, autoDelete);
        problem = null;
        return true;

        AppFileProblem Problem(AppFileProblemKind kind, NanoJsonValue where) =>
            new(kind, "/" + AutoDeleteOnProcessEndName, _document.Range(where));
    }
}

/// <summary>What a v9 app reads of itself as a whole: valid, as <see cref="V9ApplicationMetadataParser"/> gave it.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V9Application
{
    internal V9Application(AppIdentifier id, bool autoDeleteOnProcessEnd)
    {
        Id = id;
        AutoDeleteOnProcessEnd = autoDeleteOnProcessEnd;
    }

    /// <summary>The org and the name of the app.</summary>
    public AppIdentifier Id { get; }

    /// <summary>
    /// Whether the app deletes an instance when its process ends. It does so as the service owner, after the process
    /// has ended.
    /// </summary>
    public bool AutoDeleteOnProcessEnd { get; }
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
