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
    internal const string OnProcessEndName = "onProcessEnd";
    internal const string ConfirmName = "confirm";
    internal const string MinCountName = "minCount";
    internal const string MaxCountName = "maxCount";
    internal const string ActionRequiredToReadName = "actionRequiredToRead";
    internal const string ActionRequiredToWriteName = "actionRequiredToWrite";

    private readonly FormsApplicationMetadataDocument _document;

    /// <summary>Parses from a document.</summary>
    public V9ApplicationMetadataParser(FormsApplicationMetadataDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        _document = document;
    }

    /// <summary>Whether taskIds is written, including an explicit null.</summary>
    public bool HasTaskIds(DataTypeEntry dataType)
    {
        CheckEntry(dataType);
        return AppFileJson.Find(dataType.Node, TaskIdsName, out _) != 0;
    }

    /// <summary>Reads the limits and process-end deletion setting of a data type, independent of the instance flag.</summary>
    public bool TryParseDeletion(
        DataTypeEntry dataType,
        out int? maxCount,
        out bool? autoDeleteOnProcessEnd,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        CheckEntry(dataType);
        maxCount = null;
        autoDeleteOnProcessEnd = null;
        problem = null;
        const string maximum = "maxCount";
        const string logicName = V8ApplicationMetadataParser.AppLogicName;
        int count = AppFileJson.Find(dataType.Node, maximum, out var limit);
        if (count > 0)
        {
            if (count > 1 || !limit.Value.TryGetInt32(out int number))
            {
                problem = DataTypeParsing.Problem(
                    dataType,
                    count > 1 ? AppFileProblemKind.Repeated : AppFileProblemKind.WrongType,
                    maximum,
                    limit.Value
                );
                return false;
            }
            maxCount = number;
        }

        if (
            !JsonObjectFile.TryReadMember(
                _document.Range,
                dataType.Node,
                logicName,
                "/dataTypes/" + dataType.Index + "/" + logicName,
                NanoJsonType.Object,
                exactCase: false,
                out var logic,
                out problem
            )
        )
            return false;
        count = AppFileJson.Find(logic, AutoDeleteOnProcessEndName, out var flag);
        if (count == 0)
            return true;
        if (count > 1 || !flag.Value.TryGetBool(out bool enabled))
        {
            problem = DataTypeParsing.Problem(
                dataType,
                count > 1 ? AppFileProblemKind.Repeated : AppFileProblemKind.WrongType,
                logicName + "/" + AutoDeleteOnProcessEndName,
                flag.Value
            );
            return false;
        }
        autoDeleteOnProcessEnd = enabled;
        return true;
    }

    /// <summary>
    /// Parses how many data elements of a data type an instance must and may have, and the actions a user needs to
    /// read and to write them, or says what is wrong and where. A v9 app does not start with a count that is not a
    /// whole number, or an action that is not a string.
    /// </summary>
    public bool TryParseAccess(
        DataTypeEntry dataType,
        [NotNullWhen(true)] out V9DataTypeAccess? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        CheckEntry(dataType);
        value = null;
        if (dataType.Node.Type != NanoJsonType.Object)
        {
            problem = new AppFileProblem(
                AppFileProblemKind.WrongType,
                "/" + FormsApplicationMetadataDocument.DataTypesName + "/" + dataType.Index,
                dataType.Range
            );
            return false;
        }

        if (
            !TryParseCount(dataType, MinCountName, out int minCount, out problem)
            || !TryParseCount(dataType, MaxCountName, out int maxCount, out problem)
            || !TryParseAction(dataType, ActionRequiredToReadName, out string? toRead, out problem)
            || !TryParseAction(dataType, ActionRequiredToWriteName, out string? toWrite, out problem)
        )
        {
            return false;
        }

        value = new V9DataTypeAccess(minCount, maxCount, toRead, toWrite);
        return true;
    }

    // A count, which is 0 where none is written.
    private static bool TryParseCount(
        DataTypeEntry dataType,
        string name,
        out int count,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        count = 0;
        problem = null;
        int written = AppFileJson.Find(dataType.Node, name, out NanoJsonProperty property);
        if (written == 0)
        {
            return true;
        }

        if (written == 1 && property.Value.TryGetInt32(out count))
        {
            return true;
        }

        count = 0;
        problem = DataTypeParsing.Problem(
            dataType,
            written > 1 ? AppFileProblemKind.Repeated : AppFileProblemKind.WrongType,
            name,
            property.Value
        );
        return false;
    }

    // An action, which a data type names none of where none is written, or only spaces are.
    private static bool TryParseAction(
        DataTypeEntry dataType,
        string name,
        out string? action,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        problem = null;
        if (
            !AppFileJson.TryReadString(
                dataType.Node,
                name,
                out action,
                out AppFileProblemKind wrong,
                out NanoJsonValue at
            )
        )
        {
            problem = DataTypeParsing.Problem(dataType, wrong, name, at);
            return false;
        }

        if (string.IsNullOrWhiteSpace(action))
        {
            action = null;
        }

        return true;
    }

    /// <summary>Whether both spellings of the contributor list are present, even when one is null.</summary>
    public bool HasBothContributorLists(DataTypeEntry dataType)
    {
        CheckEntry(dataType);
        return AppFileJson.Find(dataType.Node, AllowedContributorsName, out _) != 0
            && AppFileJson.Find(dataType.Node, V8ApplicationMetadataParser.AllowedContributorsName, out _) != 0;
    }

    private void CheckEntry(DataTypeEntry dataType)
    {
        SerializationCompat.ThrowIfNull(dataType, nameof(dataType));
        if (!ReferenceEquals(dataType.Document, _document))
            throw new ArgumentException("The data type is not from the document this parser reads.", nameof(dataType));
    }

    /// <summary>Parses one data type as a v9 app reads it.</summary>
    public bool TryParse(
        DataTypeEntry dataType,
        [NotNullWhen(true)] out V9DataType? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        CheckEntry(dataType);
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

        // A v9 app does not start without an id that is its org and its name separated by a single '/'.
        if (id is null || !FormsApplicationId.TryParse(id, out FormsApplicationId? identifier))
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

        if (!TryParseConfirm(root, out bool? confirm, out problem))
        {
            return false;
        }

        value = new V9Application(identifier, autoDelete, confirm);
        return true;

        AppFileProblem Problem(AppFileProblemKind kind, NanoJsonValue where) =>
            new(kind, "/" + AutoDeleteOnProcessEndName, _document.Range(where));
    }

    // What onProcessEnd says of confirming, which is nothing where it or its confirm is not written or is null.
    private bool TryParseConfirm(
        NanoJsonValue root,
        out bool? confirm,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        confirm = null;
        problem = null;
        const string Path = "/" + OnProcessEndName;
        int count = AppFileJson.Find(root, OnProcessEndName, out NanoJsonProperty onProcessEnd);
        if (count > 1)
        {
            problem = new AppFileProblem(AppFileProblemKind.Repeated, Path, _document.Range(onProcessEnd.Value));
            return false;
        }

        if (count == 0 || onProcessEnd.Value.Type == NanoJsonType.Null)
        {
            return true;
        }

        if (onProcessEnd.Value.Type != NanoJsonType.Object)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, Path, _document.Range(onProcessEnd.Value));
            return false;
        }

        count = AppFileJson.Find(onProcessEnd.Value, ConfirmName, out NanoJsonProperty written);
        if (count == 0 || written.Value.Type == NanoJsonType.Null)
        {
            return true;
        }

        if (count == 1 && written.Value.TryGetBool(out bool value))
        {
            confirm = value;
            return true;
        }

        problem = new AppFileProblem(
            count > 1 ? AppFileProblemKind.Repeated : AppFileProblemKind.WrongType,
            Path + "/" + ConfirmName,
            _document.Range(written.Value)
        );
        return false;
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
    internal V9Application(FormsApplicationId id, bool autoDeleteOnProcessEnd, bool? confirmOnProcessEnd)
    {
        Id = id;
        AutoDeleteOnProcessEnd = autoDeleteOnProcessEnd;
        ConfirmOnProcessEnd = confirmOnProcessEnd;
    }

    /// <summary>The org and the name of the app as the app library reads them.</summary>
    public FormsApplicationId Id { get; }

    /// <summary>
    /// Whether the app deletes an instance when its process ends. It does so as the service owner, after the process
    /// has ended.
    /// </summary>
    public bool AutoDeleteOnProcessEnd { get; }

    /// <summary>
    /// Whether the app confirms an instance as complete for the service owner when its process ends, as
    /// <c>onProcessEnd.confirm</c> says. <c>null</c> when the file does not say, and the app then does not.
    /// </summary>
    public bool? ConfirmOnProcessEnd { get; }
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

/// <summary>
/// How many data elements of a data type an instance must and may have, and what a user needs to read and to write
/// them, as a v9 app reads it: valid, as <see cref="V9ApplicationMetadataParser"/> gave it.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V9DataTypeAccess
{
    internal V9DataTypeAccess(int minCount, int maxCount, string? actionRequiredToRead, string? actionRequiredToWrite)
    {
        MinCount = minCount;
        MaxCount = maxCount;
        ActionRequiredToRead = actionRequiredToRead;
        ActionRequiredToWrite = actionRequiredToWrite;
    }

    /// <summary>
    /// How many data elements of the type an instance must have before it can leave a task the count applies in.
    /// 0 when none is written.
    /// </summary>
    public int MinCount { get; }

    /// <summary>
    /// How many data elements of the type an instance may have in a task the count applies in. 0 when none is
    /// written, which is no limit.
    /// </summary>
    public int MaxCount { get; }

    /// <summary>
    /// The action a user needs in order to read data elements of the type, or <c>null</c> when it names none.
    /// </summary>
    public string? ActionRequiredToRead { get; }

    /// <summary>
    /// The action a user needs in order to add, change and delete data elements of the type, or <c>null</c> when it
    /// names none.
    /// </summary>
    public string? ActionRequiredToWrite { get; }
}
