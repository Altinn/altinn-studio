using System;
using System.Collections.Generic;
using System.Text;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>Why an existing settings document could not be updated.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum TaskSettingsIssue
{
    /// <summary>The settings are malformed or ambiguous.</summary>
    InvalidSettings,

    /// <summary>An existing property has a different value.</summary>
    ConflictingValue,
}

/// <summary>
/// The result of a lossless task settings edit. The caller owns the input and decides where to publish a replacement.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record TaskSettings
{
    private TaskSettings() { }

    /// <summary>The requested settings already hold, including an absent file with no required values.</summary>
    public sealed record Unchanged : TaskSettings
    {
        internal Unchanged() { }
    }

    /// <summary>The task settings need an update.</summary>
    public sealed record Changed : TaskSettings
    {
        internal Changed(ReadOnlyMemory<byte> content) => Content = content;

        /// <summary>The entire replacement document, encoded as UTF-8.</summary>
        public ReadOnlyMemory<byte> Content { get; }
    }

    /// <summary>The process or metadata rules reject the requested binding before any edit.</summary>
    public sealed record InvalidBinding : TaskSettings
    {
        internal InvalidBinding(TaskBindingIssue issue) => Issue = issue;

        /// <summary>The binding rule that prevented the edit.</summary>
        public TaskBindingIssue Issue { get; }
    }

    /// <summary>The document cannot accommodate the requested change.</summary>
    public sealed record Conflict : TaskSettings
    {
        internal Conflict(TaskSettingsIssue issue) => Issue = issue;

        /// <summary>Why the existing document could not be updated.</summary>
        public TaskSettingsIssue Issue { get; }
    }

    /// <summary>Set only the folder type, preserving any existing model binding.</summary>
    public static TaskSettings EnsureLayoutType(ReadOnlyMemory<byte>? document, string layoutType)
    {
        if (string.IsNullOrWhiteSpace(layoutType))
        {
            throw layoutType is null
                ? new ArgumentNullException(nameof(layoutType))
                : new ArgumentException("A layout type is required.", nameof(layoutType));
        }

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
        {
            return new InvalidBinding(issue);
        }

        return Edit(document, dataType, layoutType);
    }

    private static TaskSettings Edit(ReadOnlyMemory<byte>? document, string? dataType, string? layoutType)
    {
        try
        {
            var text = document is { } content ? AppFileText.Decode(content) : "{\n}";
            return InsertMissing(text, dataType, layoutType);
        }
        catch (Exception error) when (error is DecoderFallbackException or EncoderFallbackException)
        {
            return new Conflict(TaskSettingsIssue.InvalidSettings);
        }
    }

    private static TaskSettings InsertMissing(string text, string? dataType, string? layoutType)
    {
        using var reader = AppFileJson.CreateReader(allowDuplicateKeys: false);
        if (!reader.TryRead(text, out var settings, out _) || settings.Type != NanoJsonType.Object)
        {
            return new Conflict(TaskSettingsIssue.InvalidSettings);
        }

        List<string>? additions = null;
        if ((Ensure("defaultDataType", dataType) ?? Ensure("type", layoutType)) is { } issue)
        {
            return new Conflict(issue);
        }

        if (additions is null)
        {
            return new Unchanged();
        }

        // Insert at the parsed root brace, leaving the BOM, comments, trailing commas and every existing
        // value (including its spelling) intact. Strict UTF-8 round-trips the original bytes.
        string indent = text.AsSpan().Contains("\r\n".AsSpan(), StringComparison.Ordinal) ? "\r\n  " : "\n  ";
        string comma = settings.Count == 0 ? "" : ",";
        string insertion = indent + string.Join("," + indent, additions) + comma;
        return new Changed(AppFileText.Encode(text.Insert(settings.Start + 1, insertion)));

        TaskSettingsIssue? Ensure(string name, string? value)
        {
            var (existing, repeated) = AppFileJson.ReadProperty(settings, name);
            if (repeated)
            {
                return TaskSettingsIssue.InvalidSettings;
            }

            if (value is null || string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            if (existing.Type != NanoJsonType.Undefined)
            {
                return existing.StringEquals(value) ? null : TaskSettingsIssue.ConflictingValue;
            }

            var writer = new NanoJsonWriter();
            writer.WriteStringValue(value);
            (additions ??= new List<string>(2)).Add($"\"{name}\": {writer}");
            return null;
        }
    }
}
