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
        SerializationCompat.ThrowIfNull(component, nameof(component));
        if (!ReferenceEquals(component.Document, _edit.Document))
        {
            throw new ArgumentException("The component is not from the document being changed.", nameof(component));
        }

        NanoJsonValue grid = Single(component.Node, V8LayoutParser.GridName).Value;
        Remove(grid, V8LayoutParser.XlName);
        foreach (string name in V8LayoutParser.InnerGridNames)
        {
            Remove(Single(grid, name).Value, V8LayoutParser.XlName);
        }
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
}
