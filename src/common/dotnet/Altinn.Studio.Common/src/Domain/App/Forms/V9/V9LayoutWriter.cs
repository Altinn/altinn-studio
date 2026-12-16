using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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

    /// <summary>Removes a component from the page's <c>data.layout</c> list.</summary>
    public void RemoveComponent(LayoutComponentEntry component)
    {
        CheckDocument(component);
        _edit.Json.RemoveItem(component.Document.Layout, component.Node);
    }

    /// <summary>
    /// Sets the <c>target</c> of a <c>Summary2</c> component to a layout-set target naming <paramref name="taskId"/>.
    /// </summary>
    public void SetSummary2LayoutSetTarget(LayoutComponentEntry component, string taskId)
    {
        SerializationCompat.ThrowIfNull(taskId, nameof(taskId));
        Set(
            component,
            V8LayoutParser.TargetName,
            "{ \"type\": \"layoutSet\", \"taskId\": " + NanoJsonEdit.Quote(taskId) + " }"
        );
    }

    /// <summary>Adds <c>taskId</c> to the existing <c>target</c> object of a <c>Summary2</c> component.</summary>
    public void SetSummary2TargetTaskId(LayoutComponentEntry component, string taskId)
    {
        CheckDocument(component);
        SerializationCompat.ThrowIfNull(taskId, nameof(taskId));
        if (
            AppFileJson.Find(component.Node, V8LayoutParser.TargetName, out NanoJsonProperty target, exactCase: true)
                != 1
            || target.Value.Type != NanoJsonType.Object
        )
        {
            throw new InvalidOperationException("Summary2 target is not a single JSON object.");
        }

        string json = NanoJsonEdit.Quote(taskId);
        switch (
            AppFileJson.Find(target.Value, V8LayoutParser.TaskIdName, out NanoJsonProperty written, exactCase: true)
        )
        {
            case 0:
                _edit.Json.Add(target.Value, V8LayoutParser.TaskIdName, json);
                break;
            case 1:
                _edit.Json.Replace(written.Value, json);
                break;
            default:
                throw new InvalidOperationException("Summary2 target.taskId is written more than once.");
        }
    }

    /// <summary>
    /// Converts a legacy <c>Summary</c> component to <c>Summary2</c>: rewrites <c>type</c>, replaces
    /// <c>componentRef</c> with <c>target</c>, replaces <c>excludedChildren</c> with <c>overrides</c> when present,
    /// and removes Summary-only properties (<c>display</c>, <c>largeGroup</c>, <c>textResourceBindings</c>).
    /// </summary>
    public void ConvertSummaryToSummary2(
        LayoutComponentEntry component,
        string componentRef,
        string? taskId,
        ValueList<string>? excludedChildren
    )
    {
        CheckDocument(component);
        SerializationCompat.ThrowIfNull(componentRef, nameof(componentRef));
        SetType(component, V8Summary2.ComponentType);

        string targetJson = taskId is null
            ? "{ \"type\": \"component\", \"id\": " + NanoJsonEdit.Quote(componentRef) + " }"
            : "{ \"type\": \"component\", \"id\": "
                + NanoJsonEdit.Quote(componentRef)
                + ", \"taskId\": "
                + NanoJsonEdit.Quote(taskId)
                + " }";
        Remove(component, V8LayoutParser.ComponentRefName);
        _edit.Json.Add(component.Node, V8LayoutParser.TargetName, targetJson);

        if (excludedChildren is { } excluded)
        {
            string overridesJson =
                "["
                + string.Join(
                    ", ",
                    excluded.Select(id => "{ \"componentId\": " + NanoJsonEdit.Quote(id) + ", \"hidden\": true }")
                )
                + "]";
            Remove(component, V8LayoutParser.ExcludedChildrenName);
            _edit.Json.Add(component.Node, V8LayoutParser.OverridesName, overridesJson);
        }

        foreach (string name in V8LayoutParser.SummaryOnlyPropertyNames)
        {
            Remove(component, name);
        }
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

    /// <summary>Gives a data model binding of a component the name v9 knows it by.</summary>
    /// <exception cref="InvalidOperationException">
    /// The binding is not written once, or one is already written with the name.
    /// </exception>
    public void RenameDataModelBinding(LayoutComponentEntry component, string name, string newName) =>
        Rename(component, V8LayoutParser.DataModelBindingsName, name, newName);

    /// <summary>Gives a text resource binding of a component the name v9 knows it by.</summary>
    /// <exception cref="InvalidOperationException">
    /// The binding is not written once, or one is already written with the name.
    /// </exception>
    public void RenameTextResourceBinding(LayoutComponentEntry component, string name, string newName) =>
        Rename(component, V8LayoutParser.TextResourceBindingsName, name, newName);

    /// <summary>Says which types of validation a place of the page shows, in the order given.</summary>
    public void SetShownValidations(V8ShownValidations shown, IEnumerable<string> types)
    {
        SerializationCompat.ThrowIfNull(shown, nameof(shown));
        SerializationCompat.ThrowIfNull(types, nameof(types));
        if (!ReferenceEquals(shown.Document, _edit.Document))
        {
            throw new ArgumentException("The list is not from the document being changed.", nameof(shown));
        }

        _edit.Json.Replace(shown.List, "[" + string.Join(", ", types.Select(NanoJsonEdit.Quote)) + "]");
    }

    /// <summary>
    /// Makes a component take its options from one source, which v9 requires: the other sources are removed, and so
    /// is <c>secure</c> unless the options are fetched by their id.
    /// </summary>
    /// <exception cref="InvalidOperationException">Something it removes is written more than once.</exception>
    public void SetOptionSource(LayoutComponentEntry component, ComponentOptionSource source)
    {
        foreach (
            var (each, name) in new[]
            {
                (ComponentOptionSource.Source, V8LayoutParser.SourceName),
                (ComponentOptionSource.OptionsId, V8LayoutParser.OptionsIdName),
                (ComponentOptionSource.Options, V8LayoutParser.OptionsName),
            }
        )
        {
            if (each != source)
            {
                Remove(component, name);
            }
        }

        if (source != ComponentOptionSource.OptionsId)
        {
            Remove(component, V8LayoutParser.SecureName);
        }
    }

    /// <summary>
    /// Removes the hint to the browser of what to fill a component in with, which v9 takes only on a component a
    /// person types into.
    /// </summary>
    /// <exception cref="InvalidOperationException">It is written more than once.</exception>
    public void RemoveAutocomplete(LayoutComponentEntry component) =>
        Remove(component, V8LayoutParser.AutocompleteName);

    /// <summary>
    /// Removes whether the summary is compact from each override of a summary. v9 takes it only on the summary.
    /// </summary>
    /// <exception cref="InvalidOperationException">It is written more than once in an override.</exception>
    public void RemoveCompactFromOverrides(LayoutComponentEntry component)
    {
        CheckDocument(component);
        if (
            AppFileJson.Find(
                component.Node,
                V8LayoutParser.OverridesName,
                out NanoJsonProperty overrides,
                exactCase: true
            ) != 1
        )
        {
            return;
        }

        foreach (NanoJsonValue each in overrides.Value.EnumerateArray())
        {
            RemoveMember(each, V8LayoutParser.IsCompactName);
        }
    }

    /// <summary>
    /// Gives each override of a summary that names <paramref name="oldType"/> the component type
    /// <paramref name="newType"/> that v9 knows it by.
    /// </summary>
    /// <exception cref="InvalidOperationException"><c>componentType</c> is written more than once in an override.</exception>
    public void ReplaceOverrideComponentType(LayoutComponentEntry component, string oldType, string newType)
    {
        CheckDocument(component);
        SerializationCompat.ThrowIfNull(oldType, nameof(oldType));
        SerializationCompat.ThrowIfNull(newType, nameof(newType));
        if (
            AppFileJson.Find(
                component.Node,
                V8LayoutParser.OverridesName,
                out NanoJsonProperty overrides,
                exactCase: true
            ) != 1
        )
        {
            return;
        }

        string quoted = NanoJsonEdit.Quote(newType);
        foreach (NanoJsonValue each in overrides.Value.EnumerateArray())
        {
            switch (
                AppFileJson.Find(each, V8LayoutParser.ComponentTypeName, out NanoJsonProperty written, exactCase: true)
            )
            {
                case 0:
                    break;
                case 1:
                    if (written.Value.Type == NanoJsonType.String && written.Value.GetString() == oldType)
                    {
                        _edit.Json.Replace(written.Value, quoted);
                    }

                    break;
                default:
                    throw new InvalidOperationException("componentType is written more than once in an override.");
            }
        }
    }

    /// <summary>Removes a text resource binding of a component.</summary>
    /// <exception cref="InvalidOperationException">The bindings or the binding are written more than once.</exception>
    public void RemoveTextResourceBinding(LayoutComponentEntry component, string name)
    {
        CheckDocument(component);
        SerializationCompat.ThrowIfNull(name, nameof(name));
        switch (
            AppFileJson.Find(
                component.Node,
                V8LayoutParser.TextResourceBindingsName,
                out NanoJsonProperty bindings,
                exactCase: true
            )
        )
        {
            case 0:
                return;
            case 1:
                RemoveMember(bindings.Value, name);
                return;
            default:
                throw new InvalidOperationException(
                    $"'{V8LayoutParser.TextResourceBindingsName}' is written more than once."
                );
        }
    }

    /// <summary>
    /// Removes the data model bindings of a component, which v9 takes on a group only when it repeats.
    /// </summary>
    /// <exception cref="InvalidOperationException">They are written more than once.</exception>
    public void RemoveDataModelBindings(LayoutComponentEntry component) =>
        Remove(component, V8LayoutParser.DataModelBindingsName);

    /// <summary>
    /// Gives a component query parameters to fetch what it shows with, each the value of a field of the data model.
    /// The query parameters it has already stay.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The query parameters are written more than once, or one is already written with a name given.
    /// </exception>
    public void AddQueryParameters(
        LayoutComponentEntry component,
        IEnumerable<(string Name, string Field)> parameters
    ) => AddDataModelValues(component, V8LayoutParser.QueryParametersName, parameters);

    /// <summary>
    /// Makes payment details fetch the order again when a field of the data model has changed, each under a name of
    /// its own. Those it has already stay.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// They are written more than once, or one is already written with a name given.
    /// </exception>
    public void AddRefetchDependencies(
        LayoutComponentEntry component,
        IEnumerable<(string Name, string Field)> fields
    ) => AddDataModelValues(component, V8LayoutParser.RefetchDependenciesName, fields);

    /// <summary>Says when a component is hidden: <c>true</c> or <c>false</c>, or an expression.</summary>
    /// <exception cref="InvalidOperationException">It is written more than once.</exception>
    public void SetHidden(LayoutComponentEntry component, FormsExpression hidden)
    {
        SerializationCompat.ThrowIfNull(hidden, nameof(hidden));
        Set(component, V8LayoutParser.HiddenName, hidden.ToJson());
    }

    /// <summary>Says which data model binding of a list its summary shows, by the name of the binding.</summary>
    /// <exception cref="InvalidOperationException">It is written more than once.</exception>
    public void SetSummaryBinding(LayoutComponentEntry component, string binding) =>
        SetText(component, V8LayoutParser.SummaryBindingName, binding);

    /// <summary>
    /// Removes whether a person must fill in a component. v9 takes it only on a component a person fills in, and on one
    /// that a person adds items in, it takes the least number of items in its place.
    /// </summary>
    /// <exception cref="InvalidOperationException">It is written more than once.</exception>
    public void RemoveRequired(LayoutComponentEntry component) => Remove(component, V8LayoutParser.RequiredName);

    /// <summary>
    /// Removes whether a person may change what a component holds, which v9 does not take on a component that holds
    /// nothing a person changes in place.
    /// </summary>
    /// <exception cref="InvalidOperationException">It is written more than once.</exception>
    public void RemoveReadOnly(LayoutComponentEntry component) => Remove(component, V8LayoutParser.ReadOnlyName);

    /// <summary>
    /// Leaves whether a component shows that a field is optional to <c>hideOptionalIndicator</c> in the settings of
    /// the task and the app, which show it unless they say not to. Label settings with nothing else are removed.
    /// </summary>
    /// <exception cref="InvalidOperationException">The label settings or the indicator are written more than once.</exception>
    public void FollowOptionalIndicatorSettings(LayoutComponentEntry component)
    {
        CheckDocument(component);
        switch (
            AppFileJson.Find(
                component.Node,
                V8LayoutParser.LabelSettingsName,
                out NanoJsonProperty settings,
                exactCase: true
            )
        )
        {
            case 0:
                return;
            case 1:
                break;
            default:
                throw new InvalidOperationException($"'{V8LayoutParser.LabelSettingsName}' is written more than once.");
        }

        if (
            settings.Value.Type == NanoJsonType.Object
            && settings.Value.Count == 1
            && AppFileJson.Find(settings.Value, V8LayoutParser.OptionalIndicatorName, out _, exactCase: true) == 1
        )
        {
            _edit.Json.Remove(component.Node, settings);
            return;
        }

        RemoveMember(settings.Value, V8LayoutParser.OptionalIndicatorName);
    }

    // Adds to an object of a component values that are each the value of a field of the data model, as expressions.
    private void AddDataModelValues(
        LayoutComponentEntry component,
        string name,
        IEnumerable<(string Name, string Field)> values
    )
    {
        CheckDocument(component);
        SerializationCompat.ThrowIfNull(values, nameof(values));
        var added = values
            .Select(value => (value.Name, Json: "[\"dataModel\", " + NanoJsonEdit.Quote(value.Field) + "]"))
            .ToList();
        if (added.Select(value => value.Name).Distinct(StringComparer.Ordinal).Count() != added.Count)
        {
            throw new InvalidOperationException("A name is given more than once.");
        }

        string json =
            "{" + string.Join(", ", added.Select(value => NanoJsonEdit.Quote(value.Name) + ": " + value.Json)) + "}";
        switch (AppFileJson.Find(component.Node, name, out NanoJsonProperty written, exactCase: true))
        {
            case 0:
                _edit.Json.Add(component.Node, name, json);
                return;
            case 1 when written.Value.Type != NanoJsonType.Object:
                _edit.Json.Replace(written.Value, json);
                return;
            case 1:
                break;
            default:
                throw new InvalidOperationException($"'{name}' is written more than once.");
        }

        foreach (var (each, value) in added)
        {
            if (AppFileJson.Find(written.Value, each, out _, exactCase: true) != 0)
            {
                throw new InvalidOperationException($"'{each}' is already written.");
            }

            _edit.Json.Add(written.Value, each, value);
        }
    }

    private void RemoveMember(NanoJsonValue container, string name)
    {
        switch (AppFileJson.Find(container, name, out NanoJsonProperty written, exactCase: true))
        {
            case 0:
                break;
            case 1:
                _edit.Json.Remove(container, written);
                break;
            default:
                throw new InvalidOperationException($"'{name}' is written more than once.");
        }
    }

    private void Rename(LayoutComponentEntry component, string bindings, string name, string newName)
    {
        CheckDocument(component);
        SerializationCompat.ThrowIfNull(name, nameof(name));
        SerializationCompat.ThrowIfNull(newName, nameof(newName));
        if (AppFileJson.Find(component.Node, bindings, out NanoJsonProperty written, exactCase: true) != 1)
        {
            throw new InvalidOperationException($"'{bindings}' is not written once.");
        }

        if (AppFileJson.Find(written.Value, name, out NanoJsonProperty binding, exactCase: true) != 1)
        {
            throw new InvalidOperationException($"'{name}' is not written once.");
        }

        if (AppFileJson.Find(written.Value, newName, out _, exactCase: true) != 0)
        {
            throw new InvalidOperationException($"'{newName}' is already written.");
        }

        _edit.Json.Rename(written.Value, binding, newName);
    }

    private void SetText(LayoutComponentEntry component, string name, string text)
    {
        SerializationCompat.ThrowIfNull(text, nameof(text));
        Set(component, name, NanoJsonEdit.Quote(text));
    }

    private void Remove(LayoutComponentEntry component, string name)
    {
        CheckDocument(component);
        RemoveMember(component.Node, name);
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
