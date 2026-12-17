using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Platform.Storage.Interface.Enums;

namespace Altinn.Studio.Designer.Helpers;

public static class ApplicationMetadataJsonHelper
{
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
        List<string> keys = StatusKeys(jsonObj);
        string key =
            keys.Count > 0 ? keys[^1]
            : UsesPascalCaseProps(jsonObj) ? "Status"
            : "status";

        // The app reads every status the file has, so the others go
        foreach (string other in keys.SkipLast(1))
        {
            jsonObj.Remove(other);
        }
        jsonObj[key] = status.ToString();

        return jsonObj.ToJsonString(serializationOptions);
    }

    // Ignores the case of the value, as the typed ApplicationMetadata model does
    public static AppStatus? GetStatus(string json) => TryGetStatus(json, out AppStatus? status, out _) ? status : null;

    /// <summary>
    /// Reads the status as the app does: in any case, and the last when the file has several. False when the file has a
    /// status that is not an <see cref="AppStatus"/>, also an earlier one, which the app fails to read, with the value as
    /// written in <paramref name="value"/>. A missing or <c>null</c> status is no status, and reads as true.
    /// </summary>
    public static bool TryGetStatus(string json, out AppStatus? status, out string? value)
    {
        var jsonObj = ParseAndEnsureJsonObject(json);
        status = null;
        value = null;
        foreach (string key in StatusKeys(jsonObj))
        {
            if (!TryReadStatus(jsonObj[key], out status, out value))
            {
                status = null;
                return false;
            }
        }

        return true;
    }

    private static bool TryReadStatus(JsonNode? node, out AppStatus? status, out string? value)
    {
        status = null;
        value = null;
        if (node is null)
        {
            return true;
        }

        bool isString = node is JsonValue jsonValue && jsonValue.TryGetValue(out value);
        if (!isString)
        {
            value = node.ToJsonString();
            return false;
        }

        // By name only, since Enum.TryParse also takes a number
        foreach (AppStatus candidate in Enum.GetValues<AppStatus>())
        {
            if (string.Equals(candidate.ToString(), value, StringComparison.OrdinalIgnoreCase))
            {
                status = candidate;
                return true;
            }
        }

        return false;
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

    // The app reads property names in any case
    private static List<string> StatusKeys(JsonObject obj) =>
        [
            .. obj.Select(property => property.Key)
                .Where(k => string.Equals(k, "status", StringComparison.OrdinalIgnoreCase)),
        ];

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
