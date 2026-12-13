using System.Text;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>Why an existing settings document could not be updated.</summary>
internal enum V9TaskSettingsIssue
{
    InvalidSettings,
    ConflictingValue,
}

/// <summary>
/// The result of a lossless edit to a v9 task settings file. The caller owns the input and decides where to publish a replacement.
/// </summary>
internal abstract record V9TaskSettingsEdit
{
    private V9TaskSettingsEdit() { }

    internal sealed record Unchanged : V9TaskSettingsEdit
    {
        internal Unchanged() { }
    }

    internal sealed record Changed : V9TaskSettingsEdit
    {
        internal Changed(ReadOnlyMemory<byte> content) => Content = content;

        internal ReadOnlyMemory<byte> Content { get; }
    }

    internal sealed record InvalidBinding : V9TaskSettingsEdit
    {
        internal InvalidBinding(V9UiBindingIssue issue) => Issue = issue;

        internal V9UiBindingIssue Issue { get; }
    }

    internal sealed record Conflict : V9TaskSettingsEdit
    {
        internal Conflict(V9TaskSettingsIssue issue) => Issue = issue;

        internal V9TaskSettingsIssue Issue { get; }
    }

    internal static V9TaskSettingsEdit EnsureLayoutType(ReadOnlyMemory<byte>? document, string layoutType)
    {
        if (string.IsNullOrWhiteSpace(layoutType))
        {
            throw layoutType is null
                ? new ArgumentNullException(nameof(layoutType))
                : new ArgumentException("A layout type is required.", nameof(layoutType));
        }

        return Edit(document, null, layoutType);
    }

    internal static V9TaskSettingsEdit EnsureDefaultDataType(
        V9UiBindings bindings,
        string? taskId,
        string? dataType,
        ReadOnlyMemory<byte>? document,
        string? layoutType = null
    ) =>
        bindings.CheckDefaultDataType(taskId, dataType) is { } issue
            ? new InvalidBinding(issue)
            : Edit(document, dataType, layoutType);

    internal static V9TaskSettingsEdit CarryForwardDefaultDataType(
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
internal sealed class V9TaskSettingsDocument
{
    private const string DataTypeKey = "defaultDataType";
    private const string LayoutTypeKey = "type";
    private static readonly UTF8Encoding _utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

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
            int lastEnd = _insertAt;
            foreach (var property in root.EnumerateObject())
                lastEnd = property.Value.End;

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

    internal bool HasDefaultDataType { get; }
    internal string? DefaultDataType { get; }
    internal bool HasLayoutType { get; }
    internal string? LayoutType { get; }

    internal static V9TaskSettingsDocument? Parse(ReadOnlyMemory<byte> content)
    {
        try
        {
            return Parse(_utf8.GetString(content.Span));
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    internal static V9TaskSettingsDocument? Parse(string text)
    {
        using var reader = new NanoJsonReader(
            allowTrailingCommas: true,
            allowComments: true,
            allowDuplicateKeys: false
        );
        if (!reader.TryRead(text, out var root, out _) || root.Type != NanoJsonType.Object)
            return null;

        var (model, repeatedModel) = ReadProperty(root, DataTypeKey);
        var (type, repeatedType) = ReadProperty(root, LayoutTypeKey);
        return repeatedModel || repeatedType ? null : new V9TaskSettingsDocument(text, root, model, type);
    }

    private static (NanoJsonValue Value, bool IsRepeated) ReadProperty(NanoJsonValue parent, string name)
    {
        NanoJsonValue value = default;
        var repeated = false;
        foreach (var property in parent.EnumerateObject())
        {
            if (property.IsPropertyNameIgnoreCase(name.AsSpan()))
            {
                repeated = value.Type != NanoJsonType.Undefined;
                value = property.Value;
            }
        }
        return (value, repeated);
    }

    internal V9TaskSettingsEdit CompleteSubform(string? dataType) =>
        Ensure(HasDefaultDataType ? null : dataType, HasLayoutType ? null : "subform");

    internal V9TaskSettingsEdit Ensure(string? dataType, string? layoutType)
    {
        List<string>? additions = null;
        if (
            !EnsureField(DataTypeKey, dataType, HasDefaultDataType, DefaultDataType)
            || !EnsureField(LayoutTypeKey, layoutType, HasLayoutType, LayoutType)
        )
            return new V9TaskSettingsEdit.Conflict(V9TaskSettingsIssue.ConflictingValue);

        if (additions is null)
            return new V9TaskSettingsEdit.Unchanged();

        var indent = _text.AsSpan().Contains("\r\n".AsSpan(), StringComparison.Ordinal) ? "\r\n  " : "\n  ";
        var insertion = _separatorBefore + indent + string.Join("," + indent, additions) + _separatorAfter;
        try
        {
            return new V9TaskSettingsEdit.Changed(_utf8.GetBytes(_text.Insert(_insertAt, insertion)));
        }
        catch (EncoderFallbackException)
        {
            return new V9TaskSettingsEdit.Conflict(V9TaskSettingsIssue.InvalidSettings);
        }

        bool EnsureField(string name, string? value, bool present, string? existing)
        {
            if (value is null || string.IsNullOrWhiteSpace(value))
                return true;

            if (present)
                return existing == value;

            var writer = new NanoJsonWriter();
            writer.WriteStringValue(value);
            (additions ??= new List<string>(2)).Add($"\"{name}\": {writer}");
            return true;
        }
    }
}
