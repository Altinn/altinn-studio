#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Altinn.Studio.DataModeling.Generation;

/// <summary>
/// The values that the data type of a new app data model gets.
/// </summary>
public static class AppDataTypeDefaults
{
    /// <summary>
    /// The only content type in <c>allowedContentTypes</c>.
    /// </summary>
    public const string ContentType = "application/xml";

    /// <summary>
    /// The <c>maxCount</c> of the data type.
    /// </summary>
    public const int MaxCount = 1;

    /// <summary>
    /// The <c>minCount</c> of the data type.
    /// </summary>
    public const int MinCount = 1;

    /// <summary>
    /// The <c>autoCreate</c> in the <c>appLogic</c> of the data type.
    /// </summary>
    public const bool AutoCreate = true;

    /// <summary>
    /// The <c>enablePdfCreation</c> of the data type in an app older than v9. V8 enables legacy PDF generation when
    /// the property is omitted; newer apps generate PDFs with a PDF service task instead.
    /// </summary>
    public const bool EnablePdfCreationBeforeV9 = false;
}

/// <summary>
/// What <see cref="AppDataTypeJson.Apply"/> did to the application metadata.
/// </summary>
public enum AppDataTypeChange
{
    /// <summary>
    /// The data type was added.
    /// </summary>
    Added,

    /// <summary>
    /// The data type got an <c>appLogic</c> or another class reference.
    /// </summary>
    Updated,

    /// <summary>
    /// The data type already had the class reference.
    /// </summary>
    Unchanged,
}

/// <summary>
/// Reads and updates the data types of data models in the text of <c>applicationmetadata.json</c>, leaving every
/// other property as it is. Property names are matched case-insensitively and added in camelCase.
/// </summary>
public static class AppDataTypeJson
{
    private const string DataTypesProperty = "dataTypes";
    private const string IdProperty = "id";
    private const string AllowedContentTypesProperty = "allowedContentTypes";
    private const string AppLogicProperty = "appLogic";
    private const string AutoCreateProperty = "autoCreate";
    private const string ClassRefProperty = "classRef";
    private const string MaxCountProperty = "maxCount";
    private const string MinCountProperty = "minCount";
    private const string EnablePdfCreationProperty = "enablePdfCreation";
    private const string AllowAnonymousOnStatelessProperty = "allowAnonymousOnStateless";
    private const string AutoDeleteOnProcessEndProperty = "autoDeleteOnProcessEnd";
    private const string DisallowUserCreateProperty = "disallowUserCreate";
    private const string DisallowUserDeleteProperty = "disallowUserDelete";
    private const string EnableFileScanProperty = "enableFileScan";
    private const string ValidationErrorOnPendingFileScanProperty = "validationErrorOnPendingFileScan";
    private const string EnabledFileAnalyzersProperty = "enabledFileAnalysers";
    private const string EnabledFileValidatorsProperty = "enabledFileValidators";

    /// <summary>
    /// Reads the data types of the app.
    /// </summary>
    /// <returns>The data types, or none if <c>dataTypes</c> is missing or null.</returns>
    /// <exception cref="InvalidOperationException">An object has a property twice with different casing.</exception>
    public static IReadOnlyList<AppDataType> Read(JsonObject applicationMetadata)
    {
        return DataTypeObjects(applicationMetadata)
            .Select(dataType => new AppDataType(
                StringValue(dataType, IdProperty) ?? string.Empty,
                StringValue(Find(dataType, AppLogicProperty).Value as JsonObject, ClassRefProperty)
            ))
            .ToList();
    }

    /// <summary>
    /// Adds the data type of a data model, or gives the existing one an <c>appLogic</c> with the class reference.
    /// </summary>
    /// <param name="applicationMetadata">The application metadata, which is changed in place.</param>
    /// <param name="dataTypeId">The id of the data type, which is the name of the data model.</param>
    /// <param name="classRef">The class reference of the data model.</param>
    /// <param name="isV9OrNewer">Whether the app uses the v9 app backend or newer.</param>
    /// <exception cref="InvalidOperationException">
    /// More than one data type has the id, or an object has a property twice with different casing. An app reads
    /// property names case-insensitively, so it could read the one that was not updated.
    /// </exception>
    public static AppDataTypeChange Apply(
        JsonObject applicationMetadata,
        string dataTypeId,
        string classRef,
        bool isV9OrNewer
    )
    {
        JsonObject? dataType = DataTypeObjects(applicationMetadata)
            .Where(candidate => StringValue(candidate, IdProperty) == dataTypeId)
            .SingleOrDefault();

        if (dataType is null)
        {
            DataTypesArray(applicationMetadata).Add(NewDataType(dataTypeId, classRef, isV9OrNewer));
            return AppDataTypeChange.Added;
        }

        (string? appLogicKey, JsonNode? appLogicNode) = Find(dataType, AppLogicProperty);
        if (appLogicNode is not JsonObject appLogic)
        {
            dataType[appLogicKey ?? AppLogicProperty] = NewAppLogic(classRef);
            return AppDataTypeChange.Updated;
        }

        (string? classRefKey, JsonNode? classRefNode) = Find(appLogic, ClassRefProperty);
        if (AsString(classRefNode) == classRef)
        {
            return AppDataTypeChange.Unchanged;
        }

        appLogic[classRefKey ?? ClassRefProperty] = classRef;
        return AppDataTypeChange.Updated;
    }

    // Designer writes its typed model, which also has the properties that nothing sets, at the value an app reads
    // when they are missing. A new data type gets them here too, in the same order, so that it looks the same
    // whichever tool added it.
    private static JsonObject NewDataType(string dataTypeId, string classRef, bool isV9OrNewer)
    {
        JsonObject appLogic = NewAppLogic(classRef);
        appLogic[AllowAnonymousOnStatelessProperty] = false;
        appLogic[AutoDeleteOnProcessEndProperty] = false;
        appLogic[DisallowUserCreateProperty] = false;
        appLogic[DisallowUserDeleteProperty] = false;
        var dataType = new JsonObject
        {
            [IdProperty] = dataTypeId,
            [AllowedContentTypesProperty] = new JsonArray(AppDataTypeDefaults.ContentType),
            [AppLogicProperty] = appLogic,
            [MaxCountProperty] = AppDataTypeDefaults.MaxCount,
            [MinCountProperty] = AppDataTypeDefaults.MinCount,
        };
        if (!isV9OrNewer)
        {
            dataType[EnablePdfCreationProperty] = AppDataTypeDefaults.EnablePdfCreationBeforeV9;
        }

        dataType[EnableFileScanProperty] = false;
        dataType[ValidationErrorOnPendingFileScanProperty] = false;
        dataType[EnabledFileAnalyzersProperty] = new JsonArray();
        dataType[EnabledFileValidatorsProperty] = new JsonArray();
        return dataType;
    }

    private static JsonObject NewAppLogic(string classRef) =>
        new() { [AutoCreateProperty] = AppDataTypeDefaults.AutoCreate, [ClassRefProperty] = classRef };

    private static IEnumerable<JsonObject> DataTypeObjects(JsonObject applicationMetadata)
    {
        JsonNode? dataTypes = Find(applicationMetadata, DataTypesProperty).Value;
        return dataTypes switch
        {
            null => [],
            JsonArray array => array.OfType<JsonObject>(),
            _ => throw new InvalidOperationException(
                $"'{DataTypesProperty}' in the application metadata is not an array."
            ),
        };
    }

    private static JsonArray DataTypesArray(JsonObject applicationMetadata)
    {
        (string? key, JsonNode? dataTypes) = Find(applicationMetadata, DataTypesProperty);
        if (dataTypes is JsonArray array)
        {
            return array;
        }

        array = [];
        applicationMetadata[key ?? DataTypesProperty] = array;
        return array;
    }

    private static (string? Key, JsonNode? Value) Find(JsonObject? jsonObject, string propertyName)
    {
        if (jsonObject is null)
        {
            return (null, null);
        }

        List<KeyValuePair<string, JsonNode?>> matches = jsonObject
            .Where(property => string.Equals(property.Key, propertyName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return matches.Count switch
        {
            0 => (null, null),
            1 => (matches[0].Key, matches[0].Value),
            _ => throw new InvalidOperationException(
                $"The property '{propertyName}' is there more than once: {string.Join(", ", matches.Select(match => match.Key))}."
            ),
        };
    }

    private static string? StringValue(JsonObject? jsonObject, string propertyName) =>
        AsString(Find(jsonObject, propertyName).Value);

    private static string? AsString(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;
}
