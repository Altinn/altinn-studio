using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Removes from the components of a layout page what only the app frontend of a v8 app reads, through an
/// <see cref="AppFileEdit"/>. Everything it does not change stays as written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V8LayoutWriter
{
    private readonly AppFileEdit _edit;

    /// <summary>A writer into the changes of one document.</summary>
    public V8LayoutWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
    }

    /// <summary>
    /// Removes the width for the widest screens (<c>xl</c>) from the grid of a component and from the grids inside it.
    /// </summary>
    /// <exception cref="InvalidOperationException">A grid or its width is written more than once.</exception>
    public void RemoveGridXl(LayoutComponentEntry component)
    {
        CheckDocument(component);
        NanoJsonValue grid = Single(component.Node, V8LayoutParser.GridName).Value;
        Remove(grid, V8LayoutParser.XlName);
        foreach (string name in V8LayoutParser.InnerGridNames)
        {
            Remove(Single(grid, name).Value, V8LayoutParser.XlName);
        }
    }

    /// <summary>
    /// Removes whether what is typed into a component is saved while it is typed. v8 reads it as <c>true</c> or
    /// <c>false</c>, and v9 reads only how long to wait, and waits its default time when nothing is written.
    /// </summary>
    /// <exception cref="InvalidOperationException">It is written more than once.</exception>
    public void RemoveSaveWhileTyping(LayoutComponentEntry component)
    {
        CheckDocument(component);
        Remove(component.Node, V8LayoutParser.SaveWhileTypingName);
    }

    /// <summary>
    /// Removes what a button does (<c>mode</c>). v9 has a type of its own for a button that starts an instance, and
    /// takes no mode on the others.
    /// </summary>
    /// <exception cref="InvalidOperationException">It is written more than once.</exception>
    public void RemoveMode(LayoutComponentEntry component) => RemoveFrom(component, V8LayoutParser.ModeName);

    /// <summary>
    /// Removes the fields of the data model a component maps to query parameters (<c>mapping</c>), which v9 takes as
    /// expressions.
    /// </summary>
    /// <exception cref="InvalidOperationException">It is written more than once.</exception>
    public void RemoveMapping(LayoutComponentEntry component) => RemoveFrom(component, V8LayoutParser.MappingName);

    /// <summary>
    /// Removes the path of the field a list shows in its summary, which v9 takes as the name of a binding.
    /// </summary>
    /// <exception cref="InvalidOperationException">It is written more than once.</exception>
    public void RemoveBindingToShowInSummary(LayoutComponentEntry component) =>
        RemoveFrom(component, V8LayoutParser.BindingToShowInSummaryName);

    /// <summary>Removes whether a component is shown as its summary (<c>renderAsSummary</c>).</summary>
    /// <exception cref="InvalidOperationException">It is written more than once.</exception>
    public void RemoveRenderAsSummary(LayoutComponentEntry component) =>
        RemoveFrom(component, V8LayoutParser.RenderAsSummaryName);

    /// <summary>Removes whether a summary shows a component that has nothing in it (<c>forceShowInSummary</c>).</summary>
    /// <exception cref="InvalidOperationException">It is written more than once.</exception>
    public void RemoveForceShowInSummary(LayoutComponentEntry component) =>
        RemoveFrom(component, V8LayoutParser.ForceShowInSummaryName);

    /// <summary>
    /// Removes the titles a summary of a component is shown with, and the text resource bindings when nothing else is
    /// left in them.
    /// </summary>
    /// <exception cref="InvalidOperationException">The bindings or a title are written more than once.</exception>
    public void RemoveSummaryTitles(LayoutComponentEntry component)
    {
        CheckDocument(component);
        NanoJsonProperty bindings = Single(component.Node, V8LayoutParser.TextResourceBindingsName);
        if (bindings.Value.Type != NanoJsonType.Object)
        {
            return;
        }

        int titles = 0;
        foreach (string name in V8LayoutParser.SummaryTitleNames)
        {
            titles += Single(bindings.Value, name).Value.Type == NanoJsonType.Undefined ? 0 : 1;
        }

        if (titles > 0 && titles == bindings.Value.Count)
        {
            _edit.Json.Remove(component.Node, bindings);
            return;
        }

        foreach (string name in V8LayoutParser.SummaryTitleNames)
        {
            Remove(bindings.Value, name);
        }
    }

    /// <summary>Removes every text resource binding of a component, such as a divider, which shows no text.</summary>
    /// <exception cref="InvalidOperationException">They are written more than once.</exception>
    public void RemoveTextResourceBindings(LayoutComponentEntry component) =>
        RemoveFrom(component, V8LayoutParser.TextResourceBindingsName);

    private void RemoveFrom(LayoutComponentEntry component, string name)
    {
        CheckDocument(component);
        Remove(component.Node, name);
    }

    private void Remove(NanoJsonValue container, string name)
    {
        NanoJsonProperty written = Single(container, name);
        if (written.Value.Type != NanoJsonType.Undefined)
        {
            _edit.Json.Remove(container, written);
        }
    }

    // What an object has under a name, when it is written at most once.
    private static NanoJsonProperty Single(NanoJsonValue container, string name) =>
        AppFileJson.Find(container, name, out NanoJsonProperty written, exactCase: true) <= 1
            ? written
            : throw new InvalidOperationException($"'{name}' is written more than once.");

    private void CheckDocument(LayoutComponentEntry component)
    {
        SerializationCompat.ThrowIfNull(component, nameof(component));
        if (!ReferenceEquals(component.Document, _edit.Document))
        {
            throw new ArgumentException("The component is not from the document being changed.", nameof(component));
        }
    }
}
