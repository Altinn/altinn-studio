using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Writes what the app frontend of a v9 app reads of the components of a layout page into an
/// <see cref="AppFileEdit"/>. Everything it does not change stays as written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V9LayoutWriter
{
    private readonly AppFileEdit _edit;

    /// <summary>A writer into the changes of one document.</summary>
    public V9LayoutWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
    }

    /// <summary>Gives a component its type, which says what the app frontend shows it as.</summary>
    /// <exception cref="InvalidOperationException">The type is written more than once.</exception>
    public void SetType(LayoutComponentEntry component, string type) =>
        SetText(component, V8LayoutParser.TypeName, type);

    /// <summary>Gives a heading the size it is shown at, which v9 requires it to have.</summary>
    /// <exception cref="InvalidOperationException">The size is written more than once.</exception>
    public void SetSize(LayoutComponentEntry component, string size) =>
        SetText(component, V8LayoutParser.SizeName, size);

    private void SetText(LayoutComponentEntry component, string name, string text)
    {
        SerializationCompat.ThrowIfNull(component, nameof(component));
        SerializationCompat.ThrowIfNull(text, nameof(text));
        if (!ReferenceEquals(component.Document, _edit.Document))
        {
            throw new ArgumentException("The component is not from the document being changed.", nameof(component));
        }

        switch (AppFileJson.Find(component.Node, name, out NanoJsonProperty written, exactCase: true))
        {
            case 0:
                _edit.Json.Add(component.Node, name, NanoJsonEdit.Quote(text));
                break;
            case 1:
                _edit.Json.Replace(written.Value, NanoJsonEdit.Quote(text));
                break;
            default:
                throw new InvalidOperationException($"'{name}' is written more than once.");
        }
    }
}
