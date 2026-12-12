using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Common.AppEditing;

/// <summary>Why an existing settings document could not be updated.</summary>
public enum TaskSettingsIssue
{
    /// <summary>The settings are malformed or ambiguous.</summary>
    InvalidSettings,

    /// <summary>An existing property has a different value.</summary>
    ConflictingValue,
}

/// <summary>
/// The result of a lossless task settings edit. The caller owns the input and decides where to publish a replacement.
/// </summary>
public abstract record TaskSettings
{
    private TaskSettings() { }

    /// <summary>The requested settings already hold, including an absent file with no required values.</summary>
    public sealed record Unchanged : TaskSettings;

    /// <summary>The entire replacement document, encoded as UTF-8.</summary>
    public sealed record Changed(ReadOnlyMemory<byte> Content) : TaskSettings;

    /// <summary>The process or metadata rules reject the requested binding before any edit.</summary>
    public sealed record InvalidBinding(TaskBindingIssue Issue) : TaskSettings;

    /// <summary>The document cannot accommodate the requested change.</summary>
    public sealed record Conflict(TaskSettingsIssue Issue) : TaskSettings;

    private static readonly UTF8Encoding _utf8 = new(false, true);
    private static readonly JsonDocumentOptions _options = new()
    {
        AllowTrailingCommas = true,
        AllowDuplicateProperties = false,
        CommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>Set only the folder type, preserving any existing model binding.</summary>
    public static TaskSettings EnsureLayoutType(ReadOnlyMemory<byte>? document, string layoutType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(layoutType);
        return Edit(document, null, layoutType);
    }

    /// <summary>
    /// Ensure the task's binding and, where supplied, layout type. Both are checked before proposing a change.
    /// A null document means there is no file yet. A null task is a standalone folder such as a subform.
    /// </summary>
    public static TaskSettings EnsureDefaultDataType(
        TaskBindings bindings,
        string? taskId,
        string? dataType,
        ReadOnlyMemory<byte>? document,
        string? layoutType = null
    )
    {
        if (bindings.CheckDefaultDataType(taskId, dataType) is { } issue)
            return new InvalidBinding(issue);
        return Edit(document, dataType, layoutType);
    }

    private static TaskSettings Edit(ReadOnlyMemory<byte>? document, string? dataType, string? layoutType)
    {
        try
        {
            return InsertMissing(document is { } content ? content.Span : "{\n}"u8, dataType, layoutType);
        }
        catch (Exception error) when (error is DecoderFallbackException or JsonException)
        {
            return new Conflict(TaskSettingsIssue.InvalidSettings);
        }
    }

    // Insert only the missing fields at the root. Existing comments, encoding, trailing commas
    // and the spelling of unrelated values stay intact, including whitespace inside strings.
    private static TaskSettings InsertMissing(ReadOnlySpan<byte> bytes, string? dataType, string? layoutType)
    {
        int prefix = bytes.StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        var text = _utf8.GetString(bytes[prefix..]);
        if (JsonNode.Parse(text, documentOptions: _options) is not JsonObject settings)
            return new Conflict(TaskSettingsIssue.InvalidSettings);
        var additions = new List<string>(2);
        if (!Ensure("defaultDataType", dataType) || !Ensure("type", layoutType))
            return new Conflict(TaskSettingsIssue.ConflictingValue);
        if (additions.Count == 0)
            return new Unchanged();

        var reader = new Utf8JsonReader(
            bytes[prefix..],
            new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip }
        );
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            return new Conflict(TaskSettingsIssue.InvalidSettings);
        int offset = prefix + (int)reader.BytesConsumed;
        string indent = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n  " : "\n  ";
        string comma = settings.Count == additions.Count ? "" : ",";
        var insert = Encoding.UTF8.GetBytes(indent + string.Join("," + indent, additions) + comma);
        byte[] proposed = [.. bytes[..offset], .. insert, .. bytes[offset..]];
        if (!JsonNode.DeepEquals(settings, JsonNode.Parse(proposed.AsSpan(prefix), documentOptions: _options)))
            return new Conflict(TaskSettingsIssue.InvalidSettings);
        return new Changed(proposed);

        bool Ensure(string name, string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return true;
            if (settings.TryGetPropertyValue(name, out var existing))
                return JsonNode.DeepEquals(existing, JsonValue.Create(value));
            settings[name] = value;
            additions.Add($"\"{name}\": {JsonSerializer.Serialize(value)}");
            return true;
        }
    }
}
