using Altinn.Studio.Common.Domain;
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
        string? layoutType = null,
        bool isSubform = false
    )
    {
        var issue = isSubform
            ? bindings.CheckSubformDefaultDataType(dataType)
            : bindings.CheckDefaultDataType(taskId, dataType);
        return issue is { } invalid ? new InvalidBinding(invalid) : Edit(document, dataType, layoutType);
    }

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

    private readonly TextContent _content;
    private readonly int _insertAt;
    private readonly string _separatorBefore = "";
    private readonly string _separatorAfter = "";

    private V9TaskSettingsDocument(
        TextContent content,
        NanoJsonValue root,
        NanoJsonValue dataType,
        NanoJsonValue layoutType
    )
    {
        _content = content;
        var text = content.Value;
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

    internal static V9TaskSettingsDocument? Parse(ReadOnlyMemory<byte> content) =>
        TextContent.TryDecode(content.Span, out var decoded) ? Parse(decoded) : null;

    internal static V9TaskSettingsDocument? Parse(string text) =>
        TextContent.TryFrom(text, out var decoded) ? Parse(decoded) : null;

    private static V9TaskSettingsDocument? Parse(TextContent content)
    {
        using var reader = new NanoJsonReader(
            allowTrailingCommas: true,
            allowComments: true,
            allowDuplicateKeys: false
        );
        if (!reader.TryRead(content.Value, out var root, out _) || root.Type != NanoJsonType.Object)
            return null;

        var (model, repeatedModel) = ReadProperty(root, DataTypeKey);
        var (type, repeatedType) = ReadProperty(root, LayoutTypeKey);
        return repeatedModel || repeatedType ? null : new V9TaskSettingsDocument(content, root, model, type);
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

        var indent = _content.Format.NewLine + "  ";
        var insertion = _separatorBefore + indent + string.Join("," + indent, additions) + _separatorAfter;
        return _content.TryWithText(_content.Value.Insert(_insertAt, insertion), out var updated)
            ? new V9TaskSettingsEdit.Changed(updated.Encode())
            : new V9TaskSettingsEdit.Conflict(V9TaskSettingsIssue.InvalidSettings);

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
