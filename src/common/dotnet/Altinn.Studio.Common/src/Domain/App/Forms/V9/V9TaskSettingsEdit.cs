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
enum V9TaskSettingsIssue
{
    /// <summary>The settings are malformed or ambiguous.</summary>
    InvalidSettings,

    /// <summary>An existing property has a different value.</summary>
    ConflictingValue,
}

/// <summary>
/// The result of a lossless edit to a v9 task settings file. The caller owns the input and decides where to publish a replacement.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record V9TaskSettingsEdit
{
    private V9TaskSettingsEdit() { }

    /// <summary>The requested settings already hold, including an absent file with no required values.</summary>
    public sealed record Unchanged : V9TaskSettingsEdit
    {
        internal Unchanged() { }
    }

    /// <summary>The task settings need an update.</summary>
    public sealed record Changed : V9TaskSettingsEdit
    {
        internal Changed(ReadOnlyMemory<byte> content) => Content = content;

        /// <summary>The entire replacement document, encoded as UTF-8.</summary>
        public ReadOnlyMemory<byte> Content { get; }
    }

    /// <summary>The process or metadata rules reject the requested binding before any edit.</summary>
    public sealed record InvalidBinding : V9TaskSettingsEdit
    {
        internal InvalidBinding(V9UiBindingIssue issue) => Issue = issue;

        /// <summary>The binding rule that prevented the edit.</summary>
        public V9UiBindingIssue Issue { get; }
    }

    /// <summary>The document cannot accommodate the requested change.</summary>
    public sealed record Conflict : V9TaskSettingsEdit
    {
        internal Conflict(V9TaskSettingsIssue issue) => Issue = issue;

        /// <summary>Why the existing document could not be updated.</summary>
        public V9TaskSettingsIssue Issue { get; }
    }

    /// <summary>Set only the folder type, preserving any existing model binding.</summary>
    public static V9TaskSettingsEdit EnsureLayoutType(ReadOnlyMemory<byte>? document, string layoutType)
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
    public static V9TaskSettingsEdit EnsureDefaultDataType(
        V9UiBindings bindings,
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

    /// <summary>
    /// Move a reference already present in the app to a settings document. Copying the same ID
    /// requires that it exists, but does not select a declaration or create a new relationship.
    /// </summary>
    public static V9TaskSettingsEdit CarryForwardDefaultDataType(
        V9UiBindings bindings,
        string? taskId,
        string? dataType,
        ReadOnlyMemory<byte>? document,
        string? layoutType = null
    ) =>
        bindings.CheckDefaultDataType(taskId, dataType, requireUniqueIds: false) is { } issue
            ? new InvalidBinding(issue)
            : Edit(document, dataType, layoutType);

    private static V9TaskSettingsEdit Edit(ReadOnlyMemory<byte>? document, string? dataType, string? layoutType)
    {
        var settings = document is { } content ? V9TaskSettingsDocument.Parse(content) : V9TaskSettingsDocument.Empty;
        return settings?.Ensure(dataType, layoutType) ?? new Conflict(V9TaskSettingsIssue.InvalidSettings);
    }
}

/// <summary>
/// The v9 declarations that bind a task or subform folder. Property names match the runtime ignoring case,
/// while data type IDs keep their exact spelling. Only missing properties may be inserted.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V9TaskSettingsDocument
{
    private const string DataTypeKey = "defaultDataType";
    private const string LayoutTypeKey = "type";

    private readonly string _text;
    private readonly int _insertAt;
    private readonly string _separatorBefore = "";
    private readonly string _separatorAfter = "";

    private V9TaskSettingsDocument(string text, NanoJsonValue root, NanoJsonValue dataType, NanoJsonValue layoutType)
    {
        _text = text;
        _insertAt = root.Start + 1;
        if (root.Count > 0)
        {
            // Append new declarations in document order. A trailing comma or comment belongs to the
            // last property, so insert at the opening brace instead of moving that trivia to a new field.
            int lastEnd = _insertAt;
            foreach (var property in root.EnumerateObject())
            {
                lastEnd = property.Value.End;
            }
            if (text.AsSpan(lastEnd, root.End - 1 - lastEnd).Trim().IsEmpty)
            {
                _insertAt = lastEnd;
                _separatorBefore = ",";
            }
            else
            {
                _separatorAfter = ",";
            }
        }

        HasDefaultDataType = dataType.Type != NanoJsonType.Undefined;
        DefaultDataType = dataType.TryGetString(out var model) && !string.IsNullOrWhiteSpace(model) ? model : null;
        HasLayoutType = layoutType.Type != NanoJsonType.Undefined;
        LayoutType = layoutType.TryGetString(out var type) ? type : null;
    }

    internal static V9TaskSettingsDocument Empty { get; } =
        Parse("{\n}") ?? throw new InvalidOperationException("Empty settings must be a JSON object.");

    /// <summary>Whether the folder has a declaration, even if its value cannot name a data type.</summary>
    public bool HasDefaultDataType { get; }

    /// <summary>The folder's nonblank data type ID, when supplied.</summary>
    public string? DefaultDataType { get; }

    /// <summary>Whether the folder has a type declaration, even if its value is not a string.</summary>
    public bool HasLayoutType { get; }

    /// <summary>The folder's type, when supplied as a string.</summary>
    public string? LayoutType { get; }

    /// <summary>Reads UTF-8 settings, preserving a byte order mark for subsequent edits.</summary>
    public static V9TaskSettingsDocument? Parse(ReadOnlyMemory<byte> content)
    {
        try
        {
            return Parse(AppFileText.Decode(content));
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>Returns null for malformed documents or duplicate declarations, including different spellings by case.</summary>
    public static V9TaskSettingsDocument? Parse(string text)
    {
        using var reader = AppFileJson.CreateReader(allowDuplicateKeys: false);
        if (!reader.TryRead(text, out var root, out _) || root.Type != NanoJsonType.Object)
        {
            return null;
        }

        var (model, repeatedModel) = AppFileJson.ReadProperty(root, DataTypeKey);
        var (type, repeatedType) = AppFileJson.ReadProperty(root, LayoutTypeKey);
        return repeatedModel || repeatedType ? null : new V9TaskSettingsDocument(text, root, model, type);
    }

    /// <summary>
    /// Fill in the missing declarations of a standalone subform with its known data type.
    /// A folder can already be used by other tasks, so existing declarations take precedence.
    /// </summary>
    public V9TaskSettingsEdit CompleteSubform(string? dataType) =>
        Ensure(HasDefaultDataType ? null : dataType, HasLayoutType ? null : "subform");

    internal V9TaskSettingsEdit Ensure(string? dataType, string? layoutType)
    {
        List<string>? additions = null;
        if (
            !EnsureField(DataTypeKey, dataType, HasDefaultDataType, DefaultDataType)
            || !EnsureField(LayoutTypeKey, layoutType, HasLayoutType, LayoutType)
        )
        {
            return new V9TaskSettingsEdit.Conflict(V9TaskSettingsIssue.ConflictingValue);
        }

        if (additions is null)
        {
            return new V9TaskSettingsEdit.Unchanged();
        }

        // Strict UTF-8 round-trips the BOM and every byte outside the insertion.
        string indent = _text.AsSpan().Contains("\r\n".AsSpan(), StringComparison.Ordinal) ? "\r\n  " : "\n  ";
        string insertion = _separatorBefore + indent + string.Join("," + indent, additions) + _separatorAfter;
        try
        {
            return new V9TaskSettingsEdit.Changed(AppFileText.Encode(_text.Insert(_insertAt, insertion)));
        }
        catch (EncoderFallbackException)
        {
            return new V9TaskSettingsEdit.Conflict(V9TaskSettingsIssue.InvalidSettings);
        }

        bool EnsureField(string name, string? value, bool present, string? existing)
        {
            if (value is null || string.IsNullOrWhiteSpace(value))
            {
                return true;
            }

            if (present)
            {
                return existing == value;
            }

            var writer = new NanoJsonWriter();
            writer.WriteStringValue(value);
            (additions ??= new List<string>(2)).Add($"\"{name}\": {writer}");
            return true;
        }
    }
}
