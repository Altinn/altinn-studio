using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>Frontend 3 resolves a group's children by id on the same page.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class Frontend3LayoutParser
{
    private readonly Dictionary<string, LayoutComponentEntry> _byId = new(StringComparer.Ordinal);

    /// <summary>Reads the first component with each id, in page order.</summary>
    public Frontend3LayoutParser(FormsLayoutDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        var components = new List<Frontend3LayoutComponent>();
        var problems = new List<AppFileProblem>();
        if (document.Layout.Type != NanoJsonType.Array && document.Problems.Count == 0)
        {
            bool data = document.Data.Type == NanoJsonType.Object;
            problems.Add(
                new AppFileProblem(
                    AppFileProblemKind.Missing,
                    data ? FormsLayoutDocument.Path : "/data",
                    data ? document.Range(document.Data) : new TextRange(new TextPosition(1, 1), new TextPosition(1, 1))
                )
            );
        }
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in document.Components)
        {
            var node = entry.Node;
            if (node.Type != NanoJsonType.Object)
            {
                problems.Add(new AppFileProblem(AppFileProblemKind.WrongType, entry.Path, entry.Range));
                continue;
            }
            names.Clear();
            string? duplicate = null;
            foreach (var property in node.EnumerateObject())
            {
                if (!names.Add(property.Name))
                {
                    duplicate = property.Name;
                    break;
                }
            }
            if (duplicate is not null)
            {
                problems.Add(
                    new AppFileProblem(AppFileProblemKind.Repeated, entry.Path + "/" + duplicate, entry.Range)
                );
                continue;
            }
            if (!Read("id", out var id))
                continue;
            if (_byId.ContainsKey(id))
            {
                problems.Add(new AppFileProblem(AppFileProblemKind.Repeated, entry.Path + "/id", entry.Range));
                continue;
            }
            _byId.Add(id, entry);
            if (!Read("type", out var type))
                continue;
            components.Add(
                type switch
                {
                    "Group" => new Frontend3Group(entry, id),
                    "AttachmentList" => new Frontend3AttachmentList(entry, id),
                    "Input" or "TextArea" or "Address" => new Frontend3TypingComponent(entry, id, type),
                    _ => new Frontend3LayoutComponent(entry, id, type),
                }
            );

            bool Read(string name, [NotNullWhen(true)] out string? value)
            {
                var member = node.GetProperty(name);
                if (member.TryGetString(out value))
                    return true;
                problems.Add(
                    new AppFileProblem(
                        member.Type == NanoJsonType.Undefined
                            ? AppFileProblemKind.Missing
                            : AppFileProblemKind.WrongType,
                        entry.Path + "/" + name,
                        entry.Range
                    )
                );
                return false;
            }
        }
        Components = [.. components];
        Problems = [.. problems];
    }

    /// <summary>Components with a unique place on the page.</summary>
    public ValueList<Frontend3LayoutComponent> Components { get; }

    /// <summary>What kept a page or one of its components from being read.</summary>
    public ValueList<AppFileProblem> Problems { get; }

    /// <summary>A Likert scale gets its questions from the group and its answer from its single child.</summary>
    public bool TryParseLikert(
        Frontend3Group group,
        [NotNullWhen(true)] out Frontend3Likert? scale,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(group, nameof(group));
        var entry = group.Entry;
        if (!_byId.TryGetValue(group.Id, out var found) || found != entry || !group.IsLikert)
            throw new ArgumentException("Expected a Likert group on this page.", nameof(group));
        scale = null;
        var questions = entry.Node.GetProperty("dataModelBindings").GetProperty("group");
        if (questions.Type == NanoJsonType.Undefined)
        {
            problem = new AppFileProblem(
                AppFileProblemKind.Missing,
                entry.Path + "/dataModelBindings/group",
                entry.Range
            );
            return false;
        }
        if (group.SingleChildId is not { } id)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, entry.Path + "/children", entry.Range);
            return false;
        }
        if (!_byId.TryGetValue(id, out var child))
        {
            problem = new AppFileProblem(AppFileProblemKind.Missing, entry.Path + "/children/0", entry.Range);
            return false;
        }
        var answer = child.Node.GetProperty("dataModelBindings").GetProperty("simpleBinding");
        if (answer.Type == NanoJsonType.Undefined)
        {
            problem = new AppFileProblem(
                AppFileProblemKind.Missing,
                child.Path + "/dataModelBindings/simpleBinding",
                child.Range
            );
            return false;
        }
        scale = new Frontend3Likert(
            questions,
            answer,
            child.Node,
            entry.Node.GetProperty("edit").GetProperty("filter")
        );
        problem = null;
        return true;
    }
}

/// <summary>A component on a frontend 3 page, which can also contain components already written for frontend 4.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
record Frontend3LayoutComponent
{
    internal Frontend3LayoutComponent(LayoutComponentEntry entry, string id, string type)
    {
        Entry = entry;
        Id = id;
        Type = type;
    }

    /// <summary>Where this component is written.</summary>
    public LayoutComponentEntry Entry { get; }

    /// <summary>The id used by groups to refer to this component.</summary>
    public string Id { get; }

    /// <summary>The component type as written.</summary>
    public string Type { get; }

    /// <summary>The validation triggers, in order.</summary>
    public ValueList<string> Triggers => Strings("triggers");

    /// <summary>Which validation messages are shown.</summary>
    public ValueList<string> ShowValidations => Strings("showValidations");

    /// <summary>Whether the component declares bindings but names no fields.</summary>
    public bool HasEmptyBindings =>
        Entry.Node.GetProperty("dataModelBindings") is { Type: NanoJsonType.Object, Count: 0 };

    /// <summary>A frontend 3 Likert is the answer component inside a group.</summary>
    public bool IsLikertAnswer => Type == "Likert" && !HasBinding("questions") && !HasBinding("answer");

    private bool HasBinding(string name) =>
        Entry.Node.GetProperty("dataModelBindings").GetProperty(name).Type != NanoJsonType.Undefined;

    private ValueList<string> Strings(string name)
    {
        var values = new List<string>();
        foreach (var item in Entry.Node.GetProperty(name).EnumerateArray())
            if (item.TryGetString(out var text))
                values.Add(text);
        return [.. values];
    }
}

/// <summary>A field that can save as a person types.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record Frontend3TypingComponent : Frontend3LayoutComponent
{
    internal Frontend3TypingComponent(LayoutComponentEntry entry, string id, string type)
        : base(entry, id, type) { }

    /// <summary>The frontend 3 switch, absent for a numeric delay.</summary>
    public bool? SaveWhileTyping =>
        Entry.Node.GetProperty("saveWhileTyping").TryGetBool(out var enabled) ? enabled : null;
}

/// <summary>A list of attachments to show.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record Frontend3AttachmentList : Frontend3LayoutComponent
{
    internal Frontend3AttachmentList(LayoutComponentEntry entry, string id)
        : base(entry, id, "AttachmentList") { }

    /// <summary>Whether to include the generated PDF.</summary>
    public bool IncludePdf => Entry.Node.GetProperty("includePDF").TryGetBool(out var include) && include;

    /// <summary>Whether the list selects any data types explicitly.</summary>
    public bool HasDataTypes => Entry.Node.GetProperty("dataTypeIds") is { Type: NanoJsonType.Array, Count: > 0 };
}

/// <summary>Frontend 3 uses Group for both single and repeating groups.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record Frontend3Group : Frontend3LayoutComponent
{
    internal Frontend3Group(LayoutComponentEntry entry, string id)
        : base(entry, id, "Group")
    {
        var count = entry.Node.GetProperty("maxCount");
        if (count.Type == NanoJsonType.Undefined)
            Repeats = false;
        else if (
            count.Type == NanoJsonType.Number
            && decimal.TryParse(count.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
        )
            Repeats = number > 1;
        var edit = entry.Node.GetProperty("edit");
        IsLikert = Repeats == true && edit.GetProperty("mode").StringEquals("likert");
        var children = entry.Node.GetProperty("children");
        var items = children.EnumerateArray();
        if (children.Count == 1 && items.MoveNext() && items.Current.TryGetString(out var child))
            SingleChildId = child;
        var filter = edit.GetProperty("filter");
        HasFilter = filter.Type != NanoJsonType.Undefined;
        var conditions = new List<(string, string)>();
        foreach (var item in filter.EnumerateArray())
        {
            if (
                item.GetProperty("key").TryGetString(out var key)
                && item.GetProperty("value").TryGetString(out var value)
            )
                conditions.Add((key, value));
            else
                InvalidConditions++;
        }
        Conditions = [.. conditions];
    }

    /// <summary>Whether the group repeats, unknown for a nonnumeric limit.</summary>
    public bool? Repeats { get; }

    /// <summary>Whether the group shows a Likert scale.</summary>
    public bool IsLikert { get; }

    /// <summary>The id of the sole child when the group names exactly one.</summary>
    public string? SingleChildId { get; }

    /// <summary>Whether the group has a row filter, even an empty one.</summary>
    public bool HasFilter { get; }

    /// <summary>Field values a row must match.</summary>
    public ValueList<(string Key, string Value)> Conditions { get; }

    /// <summary>How many filter entries could not be read as field and value pairs.</summary>
    public int InvalidConditions { get; }

    /// <summary>Whether the group already specifies when to hide a row.</summary>
    public bool HasHiddenRow => Entry.Node.GetProperty("hiddenRow").Type != NanoJsonType.Undefined;

    /// <summary>Whether the group is shown as a panel.</summary>
    public bool HasPanel => Entry.Node.GetProperty("panel").Type != NanoJsonType.Undefined;

    /// <summary>Whether the panel refers to another group.</summary>
    public bool HasGroupReference =>
        Entry.Node.GetProperty("panel").GetProperty("groupReference").Type != NanoJsonType.Undefined;

    /// <summary>Whether to indent the contents of this group.</summary>
    public bool ShowGroupingIndicator =>
        Entry.Node.GetProperty("showGroupingIndicator").TryGetBool(out var show) && show;
}

/// <summary>The bindings and answer settings of a scale, including expressions to carry over unchanged.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record Frontend3Likert
{
    internal Frontend3Likert(NanoJsonValue questions, NanoJsonValue answer, NanoJsonValue child, NanoJsonValue filter)
    {
        Questions = questions;
        Filter = filter;
        Answer = answer;
        Title = child.GetProperty("textResourceBindings").GetProperty("title");
        var settings = new List<(string, NanoJsonValue)>();
        foreach (var name in new[] { "options", "optionsId", "secure", "sortOrder", "source", "required", "readOnly" })
        {
            var value = child.GetProperty(name);
            if (value.Type != NanoJsonType.Undefined)
                settings.Add((name, value));
        }
        Settings = [.. settings];
        Triggers = child.GetProperty("triggers");
    }

    internal NanoJsonValue Filter { get; }
    internal NanoJsonValue Questions { get; }
    internal NanoJsonValue Answer { get; }
    internal NanoJsonValue Title { get; }
    internal ValueList<(string Name, NanoJsonValue Value)> Settings { get; }
    internal NanoJsonValue Triggers { get; }
}
