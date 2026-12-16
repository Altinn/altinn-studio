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
    internal const string EFormidlingName = "eFormidling";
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

    /// <summary>Data values derived from form fields, which the mutator cannot set independently.</summary>
    public bool TryParseDataFields(
        out ValueList<V8FormField> fields,
        [NotNullWhen(false)] out AppFileProblem? problem
    ) => TryParseFields("dataFields", out fields, out problem);

    /// <summary>Presentation texts derived from form fields.</summary>
    public bool TryParsePresentationFields(
        out ValueList<V8FormField> fields,
        [NotNullWhen(false)] out AppFileProblem? problem
    ) => TryParseFields("presentationFields", out fields, out problem);

    private bool TryParseFields(
        string name,
        out ValueList<V8FormField> fields,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        fields = [];
        if (
            !JsonObjectFile.TryReadMember(
                _document.Range,
                _document.Root,
                name,
                "/" + name,
                NanoJsonType.Array,
                false,
                out var list,
                out problem
            )
        )
            return false;
        if (list.Type == NanoJsonType.Undefined)
            return true;
        var parsed = new System.Collections.Generic.List<V8FormField>();
        foreach (var item in list.EnumerateArray())
        {
            string prefix = "/" + name + "/" + parsed.Count;
            if (item.Type != NanoJsonType.Object)
            {
                problem = new AppFileProblem(AppFileProblemKind.WrongType, prefix, _document.Range(item));
                return false;
            }
            if (
                !Read(item, prefix, "id", out var id, out problem)
                || !Read(item, prefix, "dataTypeId", out var type, out problem)
                || !Read(item, prefix, "path", out var path, out problem)
            )
                return false;
            parsed.Add(new V8FormField(id, type, path));
        }
        fields = [.. parsed];
        return true;

        bool Read(
            NanoJsonValue item,
            string prefix,
            string key,
            [NotNullWhen(true)] out string? value,
            [NotNullWhen(false)] out AppFileProblem? error
        )
        {
            if (!AppFileJson.TryReadString(item, key, out value, out var kind, out var at))
                error = new AppFileProblem(kind, prefix + "/" + key, _document.Range(at));
            else if (value is null || string.IsNullOrWhiteSpace(value))
                error = new AppFileProblem(AppFileProblemKind.Missing, prefix + "/" + key, _document.Range(item));
            else
            {
                error = null;
                return true;
            }
            return false;
        }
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

    /// <summary>
    /// Parses the root-level legacy <c>eFormidling</c> block as a v8 app reads it. Gives <c>null</c> when absent or
    /// written as <c>null</c>.
    /// </summary>
    public bool TryParseEFormidling(out V8EFormidling? value, [NotNullWhen(false)] out AppFileProblem? problem)
    {
        value = null;
        problem = null;
        int count = AppFileJson.Find(_document.Root, EFormidlingName, out NanoJsonProperty property);
        if (count > 1)
        {
            problem = new AppFileProblem(
                AppFileProblemKind.Repeated,
                "/" + EFormidlingName,
                _document.Range(property.Value)
            );
            return false;
        }

        if (count == 0 || property.Value.Type == NanoJsonType.Null)
        {
            return true;
        }

        if (property.Value.Type != NanoJsonType.Object)
        {
            problem = new AppFileProblem(
                AppFileProblemKind.WrongType,
                "/" + EFormidlingName,
                _document.Range(property.Value)
            );
            return false;
        }

        NanoJsonValue block = property.Value;
        if (
            !TryReadEFormidlingString(block, "serviceId", out string? serviceId, out problem)
            || !TryReadEFormidlingString(block, "dpfShipmentType", out string? dpfShipmentType, out problem)
            || !TryReadEFormidlingString(block, "receiver", out string? receiver, out problem)
            || !TryReadEFormidlingString(block, "sendAfterTaskId", out string? sendAfterTaskId, out problem)
            || !TryReadEFormidlingString(block, "process", out string? process, out problem)
            || !TryReadEFormidlingString(block, "standard", out string? standard, out problem)
            || !TryReadEFormidlingString(block, "typeVersion", out string? typeVersion, out problem)
            || !TryReadEFormidlingString(block, "type", out string? type, out problem)
            || !TryReadEFormidlingSecurityLevel(block, out string? securityLevel, out problem)
            || !TryReadEFormidlingDataTypes(block, out ValueList<string> dataTypes, out problem)
        )
        {
            return false;
        }

        var unknown = new System.Collections.Generic.List<string>();
        foreach (NanoJsonProperty member in block.EnumerateObject())
        {
            if (!IsKnownEFormidlingProperty(member))
            {
                unknown.Add(member.Name);
            }
        }

        value = new V8EFormidling(
            serviceId,
            dpfShipmentType,
            receiver,
            sendAfterTaskId,
            process,
            standard,
            typeVersion,
            type,
            securityLevel,
            dataTypes,
            [.. unknown]
        );
        return true;
    }

    private bool TryReadEFormidlingString(
        NanoJsonValue block,
        string name,
        out string? text,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        if (
            !AppFileJson.TryReadString(
                block,
                name,
                out string? read,
                out AppFileProblemKind wrong,
                out NanoJsonValue at
            )
        )
        {
            text = null;
            problem = new AppFileProblem(wrong, "/" + EFormidlingName + "/" + name, _document.Range(at));
            return false;
        }

        text = read is not null && read.Trim().Length > 0 ? read : null;
        problem = null;
        return true;
    }

    private bool TryReadEFormidlingSecurityLevel(
        NanoJsonValue block,
        out string? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        const string name = "securityLevel";
        value = null;
        problem = null;
        int count = AppFileJson.Find(block, name, out NanoJsonProperty property);
        if (count > 1)
        {
            problem = new AppFileProblem(
                AppFileProblemKind.Repeated,
                "/" + EFormidlingName + "/" + name,
                _document.Range(property.Value)
            );
            return false;
        }

        if (count == 0 || property.Value.Type == NanoJsonType.Null)
        {
            return true;
        }

        if (property.Value.Type == NanoJsonType.Number)
        {
            value = _document.Content.Value.Substring(property.Value.Start, property.Value.End - property.Value.Start);
            return true;
        }

        if (property.Value.TryGetString(out string text) && text.Trim().Length > 0)
        {
            value = text;
            return true;
        }

        problem = new AppFileProblem(
            AppFileProblemKind.WrongType,
            "/" + EFormidlingName + "/" + name,
            _document.Range(property.Value)
        );
        return false;
    }

    private bool TryReadEFormidlingDataTypes(
        NanoJsonValue block,
        out ValueList<string> values,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        const string name = "dataTypes";
        values = [];
        problem = null;
        if (
            !JsonObjectFile.TryReadMember(
                _document.Range,
                block,
                name,
                "/" + EFormidlingName + "/" + name,
                NanoJsonType.Array,
                exactCase: false,
                out var list,
                out problem
            )
        )
            return false;
        if (list.Type == NanoJsonType.Undefined)
            return true;
        var items = new System.Collections.Generic.List<string>(list.Count);
        int index = 0;
        foreach (NanoJsonValue item in list.EnumerateArray())
        {
            if (!item.TryGetString(out string text) || text.Trim().Length == 0)
            {
                problem = new AppFileProblem(
                    AppFileProblemKind.WrongType,
                    "/" + EFormidlingName + "/" + name + "/" + index,
                    _document.Range(item)
                );
                return false;
            }

            items.Add(text);
            index++;
        }

        values = [.. items];
        return true;
    }

    private static bool IsKnownEFormidlingProperty(NanoJsonProperty property) =>
        property.IsPropertyNameIgnoreCase("serviceId".AsSpan())
        || property.IsPropertyNameIgnoreCase("dpfShipmentType".AsSpan())
        || property.IsPropertyNameIgnoreCase("receiver".AsSpan())
        || property.IsPropertyNameIgnoreCase("sendAfterTaskId".AsSpan())
        || property.IsPropertyNameIgnoreCase("process".AsSpan())
        || property.IsPropertyNameIgnoreCase("standard".AsSpan())
        || property.IsPropertyNameIgnoreCase("typeVersion".AsSpan())
        || property.IsPropertyNameIgnoreCase("type".AsSpan())
        || property.IsPropertyNameIgnoreCase("securityLevel".AsSpan())
        || property.IsPropertyNameIgnoreCase("dataTypes".AsSpan());

    /// <summary>Finds the single entry with this id, even when other properties of an entry cannot be read.</summary>
    public DataTypeEntry? FindDataType(string id)
    {
        DataTypeEntry? match = null;
        foreach (var entry in _document.DataTypes)
        {
            if (DataTypeParsing.TryParseId(entry, out var read, out _) && read == id)
            {
                if (match is not null)
                    return null;
                match = entry;
            }
        }
        return match;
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

/// <summary>
/// The legacy root-level <c>eFormidling</c> configuration of a v8 app: valid, as
/// <see cref="V8ApplicationMetadataParser.TryParseEFormidling"/> gave it.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8EFormidling
{
    internal V8EFormidling(
        string? serviceId,
        string? dpfShipmentType,
        string? receiver,
        string? sendAfterTaskId,
        string? process,
        string? standard,
        string? typeVersion,
        string? type,
        string? securityLevel,
        ValueList<string> dataTypes,
        ValueList<string> unknownProperties
    )
    {
        ServiceId = serviceId;
        DpfShipmentType = dpfShipmentType;
        Receiver = receiver;
        SendAfterTaskId = sendAfterTaskId;
        Process = process;
        Standard = standard;
        TypeVersion = typeVersion;
        Type = type;
        SecurityLevel = securityLevel;
        DataTypes = dataTypes;
        UnknownProperties = unknownProperties;
    }

    /// <summary>The legacy service identifier, which v9 resolves from receiver capabilities instead.</summary>
    public string? ServiceId { get; }

    /// <summary>Optional DPF shipment type.</summary>
    public string? DpfShipmentType { get; }

    /// <summary>Optional receiver organization number.</summary>
    public string? Receiver { get; }

    /// <summary>The process task after which v8 sent the shipment.</summary>
    public string? SendAfterTaskId { get; }

    /// <summary>The eFormidling process identifier.</summary>
    public string? Process { get; }

    /// <summary>The eFormidling document standard.</summary>
    public string? Standard { get; }

    /// <summary>The eFormidling document type version.</summary>
    public string? TypeVersion { get; }

    /// <summary>The eFormidling document type.</summary>
    public string? Type { get; }

    /// <summary>The security level as written (number or string).</summary>
    public string? SecurityLevel { get; }

    /// <summary>Data type IDs included in the shipment.</summary>
    public ValueList<string> DataTypes { get; }

    /// <summary>Property names inside the block that v8 did not read.</summary>
    public ValueList<string> UnknownProperties { get; }

    /// <summary>Whether the block sets no eFormidling configuration property.</summary>
    public bool IsEmpty =>
        ServiceId is null
        && DpfShipmentType is null
        && Receiver is null
        && SendAfterTaskId is null
        && Process is null
        && Standard is null
        && TypeVersion is null
        && Type is null
        && SecurityLevel is null
        && DataTypes.Count == 0;
}

/// <summary>A named value the app derives from a path in a form.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8FormField
{
    internal V8FormField(string id, string dataTypeId, string path) => (Id, DataTypeId, Path) = (id, dataTypeId, path);

    /// <summary>The key of the derived value.</summary>
    public string Id { get; }

    /// <summary>The form's data type.</summary>
    public string DataTypeId { get; }

    /// <summary>The field within the model.</summary>
    public string Path { get; }
}
