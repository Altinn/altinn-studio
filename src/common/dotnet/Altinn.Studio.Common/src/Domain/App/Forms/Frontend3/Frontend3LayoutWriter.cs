using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>Writes the parts of a layout that belong to frontend 3.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class Frontend3LayoutWriter
{
    private readonly AppFileEdit _edit;

    /// <summary>Writes into the edits of one page.</summary>
    public Frontend3LayoutWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
    }

    /// <summary>Removes the component, leaving its children on the page.</summary>
    public void RemoveComponent(LayoutComponentEntry entry)
    {
        Check(entry);
        _edit.Json.RemoveItem(entry.Document.Layout, entry.Node);
    }

    /// <summary>Removes the row filter from the editing settings.</summary>
    public void RemoveFilter(LayoutComponentEntry entry)
    {
        Check(entry);
        Remove(entry.Node.GetProperty("edit"), "filter");
    }

    /// <summary>Removes the group binding, editing settings and list of children.</summary>
    public void RemoveGroup(LayoutComponentEntry entry)
    {
        Check(entry);
        Remove(entry.Node.GetProperty("dataModelBindings"), "group");
        Remove(entry.Node, "edit");
        Remove(entry.Node, "children");
        RemoveMaxCount(entry);
    }

    /// <summary>The child can supply triggers that apply to the scale as a whole.</summary>
    public void SetLikertTriggers(LayoutComponentEntry entry, Frontend3Likert scale)
    {
        Check(entry);
        SerializationCompat.ThrowIfNull(scale, nameof(scale));
        if (scale.Triggers.Type == NanoJsonType.Undefined)
            return;
        var previous = entry.Node.GetProperty("triggers");
        if (previous.Type == NanoJsonType.Undefined)
            _edit.Json.Add(entry.Node, "triggers", scale.Triggers.ToString());
        else
            _edit.Json.Replace(previous, scale.Triggers.ToString());
    }

    /// <summary>Removes <c>saveWhileTyping</c> when present.</summary>
    public bool RemoveSaveWhileTyping(LayoutComponentEntry entry) => RemoveFrom(entry, "saveWhileTyping");

    /// <summary>Removes <c>maxCount</c> when present.</summary>
    public bool RemoveMaxCount(LayoutComponentEntry entry) => RemoveFrom(entry, "maxCount");

    /// <summary>Removes <c>panel</c> when present.</summary>
    public bool RemovePanel(LayoutComponentEntry entry) => RemoveFrom(entry, "panel");

    /// <summary>Removes <c>showGroupingIndicator</c> when present.</summary>
    public bool RemoveShowGroupingIndicator(LayoutComponentEntry entry) => RemoveFrom(entry, "showGroupingIndicator");

    /// <summary>Removes <c>triggers</c> when present.</summary>
    public bool RemoveTriggers(LayoutComponentEntry entry) => RemoveFrom(entry, "triggers");

    /// <summary>Removes <c>showValidations</c> when present.</summary>
    public bool RemoveShowValidations(LayoutComponentEntry entry) => RemoveFrom(entry, "showValidations");

    /// <summary>Removes <c>includePDF</c> when present.</summary>
    public bool RemoveIncludePdf(LayoutComponentEntry entry) => RemoveFrom(entry, "includePDF");

    /// <summary>Removes <c>componentType</c> when present.</summary>
    public bool RemoveComponentType(LayoutComponentEntry entry) => RemoveFrom(entry, "componentType");

    /// <summary>Removes <c>textResourceId</c> when present.</summary>
    public bool RemoveTextResourceId(LayoutComponentEntry entry) => RemoveFrom(entry, "textResourceId");

    /// <summary>Removes <c>customType</c> when present.</summary>
    public bool RemoveCustomType(LayoutComponentEntry entry) => RemoveFrom(entry, "customType");

    /// <summary>Removes <c>description</c> when present.</summary>
    public bool RemoveDescription(LayoutComponentEntry entry) => RemoveFrom(entry, "description");

    /// <summary>Removes <c>pageRef</c> when present.</summary>
    public bool RemovePageRef(LayoutComponentEntry entry) => RemoveFrom(entry, "pageRef");

    /// <summary>Removes <c>required</c> when present.</summary>
    public bool RemoveRequired(LayoutComponentEntry entry) => RemoveFrom(entry, "required");

    /// <summary>Removes <c>readOnly</c> when present.</summary>
    public bool RemoveReadOnly(LayoutComponentEntry entry) => RemoveFrom(entry, "readOnly");

    /// <summary>Removes <c>dataModelBindings</c> when present.</summary>
    public bool RemoveDataModelBindings(LayoutComponentEntry entry) => RemoveFrom(entry, "dataModelBindings");

    /// <summary>Removes <c>size</c> when present.</summary>
    public bool RemoveSize(LayoutComponentEntry entry) => RemoveFrom(entry, "size");

    /// <summary>Removes <c>textResourceBindings</c> when present.</summary>
    public bool RemoveTextResourceBindings(LayoutComponentEntry entry) => RemoveFrom(entry, "textResourceBindings");

    private bool RemoveFrom(LayoutComponentEntry entry, string name)
    {
        Check(entry);
        return Remove(entry.Node, name);
    }

    private bool Remove(NanoJsonValue container, string name)
    {
        switch (AppFileJson.Find(container, name, out var property, exactCase: true))
        {
            case 0:
                return false;
            case 1:
                _edit.Json.Remove(container, property);
                return true;
            default:
                throw new InvalidOperationException($"'{name}' is written more than once.");
        }
    }

    private void Check(LayoutComponentEntry entry)
    {
        SerializationCompat.ThrowIfNull(entry, nameof(entry));
        if (!ReferenceEquals(entry.Document, _edit.Document))
            throw new ArgumentException("The component is from another page.", nameof(entry));
    }
}
