using System;
using System.Globalization;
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

    /// <summary>
    /// Says whether a date picker stores the time with the date. v9 stores only the date when nothing is written.
    /// </summary>
    /// <exception cref="InvalidOperationException">It is written more than once.</exception>
    public void SetTimeStamp(LayoutComponentEntry component, bool timeStamp) =>
        Set(component, V8LayoutParser.TimeStampName, timeStamp ? "true" : "false");

    /// <summary>Gives a date picker the format it shows dates in, written with the tokens of Unicode.</summary>
    /// <exception cref="InvalidOperationException">It is written more than once.</exception>
    public void SetFormat(LayoutComponentEntry component, string format) =>
        SetText(component, V8LayoutParser.FormatName, format);

    /// <summary>Makes navigation buttons show the back button, which v9 does when nothing else is written.</summary>
    /// <exception cref="InvalidOperationException">Whether it is shown is written more than once.</exception>
    public void ShowBackButton(LayoutComponentEntry component) => Remove(component, V8LayoutParser.ShowBackButtonName);

    /// <summary>
    /// Says how long a component a person types into waits, in milliseconds, before it saves what is typed.
    /// </summary>
    /// <exception cref="InvalidOperationException">It is written more than once.</exception>
    public void SetSaveWhileTyping(LayoutComponentEntry component, int milliseconds) =>
        Set(component, V8LayoutParser.SaveWhileTypingName, milliseconds.ToString(CultureInfo.InvariantCulture));

    private void SetText(LayoutComponentEntry component, string name, string text)
    {
        SerializationCompat.ThrowIfNull(text, nameof(text));
        Set(component, name, NanoJsonEdit.Quote(text));
    }

    private void Remove(LayoutComponentEntry component, string name)
    {
        CheckDocument(component);
        switch (AppFileJson.Find(component.Node, name, out NanoJsonProperty written, exactCase: true))
        {
            case 0:
                break;
            case 1:
                _edit.Json.Remove(component.Node, written);
                break;
            default:
                throw new InvalidOperationException($"'{name}' is written more than once.");
        }
    }

    private void Set(LayoutComponentEntry component, string name, string json)
    {
        CheckDocument(component);
        switch (AppFileJson.Find(component.Node, name, out NanoJsonProperty written, exactCase: true))
        {
            case 0:
                _edit.Json.Add(component.Node, name, json);
                break;
            case 1:
                _edit.Json.Replace(written.Value, json);
                break;
            default:
                throw new InvalidOperationException($"'{name}' is written more than once.");
        }
    }

    private void CheckDocument(LayoutComponentEntry component)
    {
        SerializationCompat.ThrowIfNull(component, nameof(component));
        if (!ReferenceEquals(component.Document, _edit.Document))
        {
            throw new ArgumentException("The component is not from the document being changed.", nameof(component));
        }
    }
}
