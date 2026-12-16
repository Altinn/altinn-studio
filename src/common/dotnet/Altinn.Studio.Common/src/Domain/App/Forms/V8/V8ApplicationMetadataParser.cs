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
    internal const string EnablePdfCreationName = "enablePdfCreation";
    internal const string AppLogicName = "appLogic";
    internal const string ClassRefName = "classRef";
    internal const string AutoCreateName = "autoCreate";
    internal const string ShadowFieldsName = "shadowFields";
    internal const string SaveToDataTypeName = "saveToDataType";

    private readonly FormsApplicationMetadataDocument _document;

    /// <summary>Parses from a document.</summary>
    public V8ApplicationMetadataParser(FormsApplicationMetadataDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        _document = document;
    }

    /// <summary>
    /// Parses the root-level <c>enablePdfCreation</c> flag as a v8 app reads it. Gives <c>null</c> when absent.
    /// </summary>
    public bool TryParseEnablePdfCreation(out bool? value, [NotNullWhen(false)] out AppFileProblem? problem)
    {
        value = null;
        problem = null;
        int count = AppFileJson.Find(_document.Root, EnablePdfCreationName, out NanoJsonProperty property);
        if (count > 1)
        {
            problem = new AppFileProblem(
                AppFileProblemKind.Repeated,
                "/" + EnablePdfCreationName,
                _document.Range(property.Value)
            );
            return false;
        }

        if (count == 0)
        {
            return true;
        }

        if (property.Value.TryGetBool(out bool enabled))
        {
            value = enabled;
            return true;
        }

        problem = new AppFileProblem(
            AppFileProblemKind.WrongType,
            "/" + EnablePdfCreationName,
            _document.Range(property.Value)
        );
        return false;
    }

    /// <summary>Whether <c>enablePdfCreation</c> is written on a data type, even if it or the data type is invalid.</summary>
    public bool HasEnablePdfCreation(DataTypeEntry dataType)
    {
        SerializationCompat.ThrowIfNull(dataType, nameof(dataType));
        if (!ReferenceEquals(dataType.Document, _document))
        {
            throw new ArgumentException("The data type is not from the document this parser reads.", nameof(dataType));
        }

        return AppFileJson.Find(dataType.Node, EnablePdfCreationName, out _) > 0;
    }

    /// <summary>Parses a data type's <c>appLogic</c> section alone, or says what is wrong with it and where.</summary>
    public bool TryParseAppLogic(
        DataTypeEntry dataType,
        out V8DataTypeAppLogic? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(dataType, nameof(dataType));
        if (!ReferenceEquals(dataType.Document, _document))
        {
            throw new ArgumentException("The data type is not from the document this parser reads.", nameof(dataType));
        }

        return TryReadAppLogic(dataType, out value, out problem);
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

        if (
            !TryReadEnablePdfCreation(dataType, out bool? enablePdfCreation, out problem)
            || !TryReadAppLogic(dataType, out V8DataTypeAppLogic? appLogic, out problem)
        )
        {
            return false;
        }

        // An empty task is no task.
        value = new V8DataType(
            id,
            taskId is { Length: > 0 } ? taskId : null,
            contributors,
            appLogic?.ClassRef,
            enablePdfCreation,
            appLogic?.AutoCreate ?? false,
            appLogic?.SaveShadowFieldsTo
        );
        return true;
    }

    // Whether the data type enables legacy PDF creation. Null when absent; JSON null or non-bool is invalid.
    private static bool TryReadEnablePdfCreation(
        DataTypeEntry dataType,
        out bool? enabled,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        enabled = null;
        problem = null;
        int count = AppFileJson.Find(dataType.Node, EnablePdfCreationName, out NanoJsonProperty property);
        if (count > 1)
        {
            problem = DataTypeParsing.Problem(
                dataType,
                AppFileProblemKind.Repeated,
                EnablePdfCreationName,
                property.Value
            );
            return false;
        }

        if (count == 0)
        {
            return true;
        }

        if (property.Value.TryGetBool(out bool value))
        {
            enabled = value;
            return true;
        }

        problem = DataTypeParsing.Problem(
            dataType,
            AppFileProblemKind.WrongType,
            EnablePdfCreationName,
            property.Value
        );
        return false;
    }

    // The appLogic of a data type: its model class, whether the backend creates an element when its task starts,
    // and the data type it saves shadow fields to.
    private static bool TryReadAppLogic(
        DataTypeEntry dataType,
        out V8DataTypeAppLogic? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        value = null;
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
                out string? classRef,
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

        bool autoCreate = false;
        int autoCount = AppFileJson.Find(logic.Value, AutoCreateName, out NanoJsonProperty autoProperty);
        if (autoCount > 1)
        {
            problem = DataTypeParsing.Problem(
                dataType,
                AppFileProblemKind.Repeated,
                AppLogicName + "/" + AutoCreateName,
                autoProperty.Value
            );
            return false;
        }

        if (
            autoCount == 1
            && autoProperty.Value.Type != NanoJsonType.Null
            && !autoProperty.Value.TryGetBool(out autoCreate)
        )
        {
            problem = DataTypeParsing.Problem(
                dataType,
                AppFileProblemKind.WrongType,
                AppLogicName + "/" + AutoCreateName,
                autoProperty.Value
            );
            return false;
        }

        string? saveShadowFieldsTo = null;
        int shadowCount = AppFileJson.Find(logic.Value, ShadowFieldsName, out NanoJsonProperty shadowProperty);
        if (shadowCount > 1)
        {
            problem = DataTypeParsing.Problem(
                dataType,
                AppFileProblemKind.Repeated,
                AppLogicName + "/" + ShadowFieldsName,
                shadowProperty.Value
            );
            return false;
        }

        if (shadowCount == 1 && shadowProperty.Value.Type != NanoJsonType.Null)
        {
            if (shadowProperty.Value.Type != NanoJsonType.Object)
            {
                problem = DataTypeParsing.Problem(
                    dataType,
                    AppFileProblemKind.WrongType,
                    AppLogicName + "/" + ShadowFieldsName,
                    shadowProperty.Value
                );
                return false;
            }

            if (
                !AppFileJson.TryReadString(
                    shadowProperty.Value,
                    SaveToDataTypeName,
                    out saveShadowFieldsTo,
                    out AppFileProblemKind shadowWrong,
                    out NanoJsonValue shadowAt
                )
            )
            {
                problem = DataTypeParsing.Problem(
                    dataType,
                    shadowWrong,
                    AppLogicName + "/" + ShadowFieldsName + "/" + SaveToDataTypeName,
                    shadowAt
                );
                return false;
            }

            if (saveShadowFieldsTo is { Length: 0 })
            {
                saveShadowFieldsTo = null;
            }
        }

        value = new V8DataTypeAppLogic(classRef, autoCreate, saveShadowFieldsTo);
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
    internal V8DataType(
        string id,
        string? taskId,
        ValueList<string>? allowedContributors,
        string? classRef,
        bool? enablePdfCreation,
        bool autoCreate,
        string? saveShadowFieldsTo
    )
    {
        Id = id;
        ClassRef = classRef;
        TaskId = taskId;
        AllowedContributors = allowedContributors;
        EnablePdfCreation = enablePdfCreation;
        AutoCreate = autoCreate;
        SaveShadowFieldsTo = saveShadowFieldsTo;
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

    /// <summary>
    /// Whether the legacy <c>enablePdfCreation</c> flag is written on the data type, or <c>null</c> when absent.
    /// </summary>
    public bool? EnablePdfCreation { get; }

    /// <summary>Whether the backend creates a data element of this type when its task starts.</summary>
    public bool AutoCreate { get; }

    /// <summary>
    /// The data type this data type saves its shadow fields to when its task ends, or <c>null</c> when none is set.
    /// </summary>
    public string? SaveShadowFieldsTo { get; }
}

/// <summary>The <c>appLogic</c> section of a v8 data type: valid, as <see cref="V8ApplicationMetadataParser"/> gave it.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8DataTypeAppLogic
{
    internal V8DataTypeAppLogic(string? classRef, bool autoCreate, string? saveShadowFieldsTo)
    {
        ClassRef = classRef;
        AutoCreate = autoCreate;
        SaveShadowFieldsTo = saveShadowFieldsTo;
    }

    /// <summary>The full name of the class of the data model, or <c>null</c> when none is set.</summary>
    public string? ClassRef { get; }

    /// <summary>Whether the backend creates a data element of this type when its task starts.</summary>
    public bool AutoCreate { get; }

    /// <summary>The data type shadow fields are saved to, or <c>null</c> when none is set.</summary>
    public string? SaveShadowFieldsTo { get; }
}
