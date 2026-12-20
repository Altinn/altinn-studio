using System;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Platform.Storage.Interface.Enums;

namespace Altinn.Studio.Designer.Helpers;

public static class ApplicationMetadataJsonHelper
{
    // Matches how Designer writes applicationmetadata.json, so setting the status keeps the file's formatting
    private static readonly JsonSerializerOptions s_repositoryJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string SetCopyInstanceEnabled(
        string json,
        bool enabled,
        JsonSerializerOptions? serializationOptions = null
    )
    {
        var jsonObj = ParseAndEnsureJsonObject(json);
        bool usesPascalCase = UsesPascalCaseProps(jsonObj);
        var keys = new
        {
            CopyInstance = usesPascalCase ? "CopyInstanceSettings" : "copyInstanceSettings",
            Enabled = usesPascalCase ? "Enabled" : "enabled",
        };

        if (jsonObj[keys.CopyInstance] is not JsonObject config)
        {
            config = new JsonObject();
            jsonObj[keys.CopyInstance] = config;
        }

        config[keys.Enabled] = enabled;

        return jsonObj.ToJsonString(serializationOptions);
    }

    public static string SetId(string json, string id, JsonSerializerOptions? serializationOptions = null)
    {
        var jsonObj = ParseAndEnsureJsonObject(json);
        string key = UsesPascalCaseProps(jsonObj) ? "Id" : "id";

        jsonObj[key] = id;

        return jsonObj.ToJsonString(serializationOptions);
    }

    public static string SetVersionId(string json, string versionId, JsonSerializerOptions? serializationOptions = null)
    {
        var jsonObj = ParseAndEnsureJsonObject(json);
        string key = UsesPascalCaseProps(jsonObj) ? "VersionId" : "versionId";

        jsonObj[key] = versionId;

        return jsonObj.ToJsonString(serializationOptions);
    }

    public static string SetStatus(string json, AppStatus status, JsonSerializerOptions? serializationOptions = null)
    {
        var jsonObj = ParseAndEnsureJsonObject(json);
        string key = UsesPascalCaseProps(jsonObj) ? "Status" : "status";

        jsonObj[key] = status.ToString();

        return jsonObj.ToJsonString(serializationOptions);
    }

    /// <summary>
    /// Sets the status in the content of applicationmetadata.json as it is kept in an app repository.
    /// </summary>
    public static string SetStatusInRepositoryFile(string json, AppStatus status)
    {
        string updatedJson = SetStatus(json, status, s_repositoryJsonOptions);
        return json.EndsWith('\n') ? updatedJson + s_repositoryJsonOptions.NewLine : updatedJson;
    }

    /// <summary>
    /// Whether two versions of applicationmetadata.json hold the same metadata, apart from the status.
    /// </summary>
    public static bool EqualExceptStatus(string json, string otherJson) =>
        JsonNode.DeepEquals(WithoutStatus(json), WithoutStatus(otherJson));

    private static JsonObject WithoutStatus(string json)
    {
        var jsonObj = ParseAndEnsureJsonObject(json);
        jsonObj.Remove(UsesPascalCaseProps(jsonObj) ? "Status" : "status");
        return jsonObj;
    }

    // Ignores the case of the value, as the typed ApplicationMetadata model does
    public static AppStatus? GetStatus(string json)
    {
        var jsonObj = ParseAndEnsureJsonObject(json);
        string key = UsesPascalCaseProps(jsonObj) ? "Status" : "status";

        return
            jsonObj[key] is JsonValue value
            && value.TryGetValue(out string? status)
            && Enum.TryParse(status, ignoreCase: true, out AppStatus appStatus)
            && Enum.IsDefined(appStatus)
            ? appStatus
            : null;
    }

    private static JsonObject ParseAndEnsureJsonObject(string json)
    {
        JsonNode? rootNode = JsonNode.Parse(json);
        if (rootNode is not JsonObject jsonObj)
        {
            throw new InvalidOperationException(
                $"Invalid JSON input: Expected a JSON object, got {rootNode?.GetType().Name}"
            );
        }

        return jsonObj;
    }

    private static bool UsesPascalCaseProps(JsonObject obj)
    {
        foreach (var property in obj)
        {
            if (string.IsNullOrEmpty(property.Key))
            {
                continue;
            }

            return char.IsUpper(property.Key[0]);
        }

        return false;
    }
}
