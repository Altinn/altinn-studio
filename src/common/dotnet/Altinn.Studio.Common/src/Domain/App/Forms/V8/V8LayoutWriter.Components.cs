using System;
using System.Globalization;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

sealed partial class V8LayoutWriter
{
    /// <summary>Sets the component type.</summary>
    public void SetType(LayoutComponentEntry entry, string type) => Set(entry, "type", NanoJsonEdit.Quote(type));

    /// <summary>Sets the wait before saving typed input.</summary>
    public void SetSaveWhileTyping(LayoutComponentEntry entry, int milliseconds) =>
        Set(entry, "saveWhileTyping", milliseconds.ToString(CultureInfo.InvariantCulture));

    /// <summary>Sets how a group's contents are marked.</summary>
    public void SetGroupingIndicator(LayoutComponentEntry entry, string indicator) =>
        Set(entry, "groupingIndicator", NanoJsonEdit.Quote(indicator));

    /// <summary>Sets the condition under which a row is hidden.</summary>
    public void SetHiddenRow(LayoutComponentEntry entry, FormsExpression condition)
    {
        SerializationCompat.ThrowIfNull(condition, nameof(condition));
        Set(entry, "hiddenRow", condition.ToJson());
    }

    /// <summary>Sets the questions, answer and options on a single scale.</summary>
    public void SetLikert(LayoutComponentEntry entry, Frontend3Likert scale)
    {
        CheckDocument(entry);
        SerializationCompat.ThrowIfNull(scale, nameof(scale));
        SetType(entry, "Likert");
        if (scale.Filter.Type != NanoJsonType.Undefined)
            Set(entry, "filter", scale.Filter.ToString());
        var bindings = Single(entry.Node, "dataModelBindings").Value;
        Add(bindings, "questions", scale.Questions.ToString());
        Add(bindings, "answer", scale.Answer.ToString());
        if (scale.Title.Type != NanoJsonType.Undefined)
        {
            var texts = Single(entry.Node, "textResourceBindings").Value;
            if (texts.Type == NanoJsonType.Object)
                Add(texts, "questions", scale.Title.ToString());
            else
                Set(entry, "textResourceBindings", "{\"questions\":" + scale.Title.ToString() + "}");
        }
        foreach (var (name, value) in scale.Settings)
            Set(entry, name, value.ToString());
    }

    /// <summary>Shows all validation messages when saving a row.</summary>
    public void ValidateOnSaveRow(LayoutComponentEntry entry)
    {
        CheckDocument(entry);
        Add(entry.Node, "validateOnSaveRow", """["All"]""");
    }

    /// <summary>Shows all validation messages for the selected pages when moving forward.</summary>
    public void ValidateOnForward(LayoutComponentEntry entry, string page) =>
        Validate(entry, "validateOnForward", page);

    /// <summary>Shows all validation messages for the selected pages when going to the next page.</summary>
    public void ValidateOnNext(LayoutComponentEntry entry, string page) => Validate(entry, "validateOnNext", page);

    private void Validate(LayoutComponentEntry entry, string name, string page)
    {
        CheckDocument(entry);
        Add(entry.Node, name, "{\"page\":" + NanoJsonEdit.Quote(page) + ",\"show\":[\"All\"]}");
    }

    /// <summary>Gives a text binding its new name, replacing any previous binding under that name.</summary>
    public bool RenameTextResourceBinding(LayoutComponentEntry entry, string from, string to)
    {
        CheckDocument(entry);
        var bindings = Single(entry.Node, "textResourceBindings").Value;
        var source = Single(bindings, from);
        if (source.Value.Type == NanoJsonType.Undefined)
            return false;
        var target = Single(bindings, to);
        if (target.Value.Type == NanoJsonType.Undefined)
            _edit.Json.Rename(bindings, source, to);
        else
        {
            _edit.Json.Replace(target.Value, source.Value.ToString());
            _edit.Json.Remove(bindings, source);
        }
        return true;
    }

    /// <summary>Includes a data type once in the attachment list.</summary>
    public void IncludeDataType(LayoutComponentEntry entry, string id)
    {
        CheckDocument(entry);
        var ids = Single(entry.Node, "dataTypeIds").Value;
        if (ids.Type != NanoJsonType.Array)
        {
            Set(entry, "dataTypeIds", "[" + NanoJsonEdit.Quote(id) + "]");
            return;
        }
        foreach (var item in ids.EnumerateArray())
            if (item.StringEquals(id))
                return;
        _edit.Json.AddItem(ids, NanoJsonEdit.Quote(id));
    }

    private void Add(NanoJsonValue container, string name, string json)
    {
        if (Single(container, name).Value.Type != NanoJsonType.Undefined)
            throw new InvalidOperationException($"'{name}' is already written.");
        _edit.Json.Add(container, name, json);
    }

    private void Set(LayoutComponentEntry entry, string name, string json)
    {
        CheckDocument(entry);
        var current = Single(entry.Node, name).Value;
        if (current.Type == NanoJsonType.Undefined)
            _edit.Json.Add(entry.Node, name, json);
        else
            _edit.Json.Replace(current, json);
    }
}
