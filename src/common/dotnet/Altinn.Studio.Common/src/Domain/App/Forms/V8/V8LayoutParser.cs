using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Parses the components of a <see cref="FormsLayoutDocument"/> as the app frontend of a v8 app reads them. A
/// component either parses into a valid <see cref="V8LayoutComponent"/> or gives an <see cref="AppFileProblem"/>, and
/// one that does not parse does not keep the others from being parsed.
/// </summary>
/// <remarks>
/// Every component has an id and a type. What else it has depends on its type, so a component of a type that is known
/// here parses into the record of that type, such as <see cref="V8Header"/>.
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V8LayoutParser
{
    internal const string IdName = "id";
    internal const string TypeName = "type";
    internal const string SizeName = "size";
    internal const string TimeStampName = "timeStamp";
    internal const string FormatName = "format";
    internal const string GridName = "grid";
    internal const string XlName = "xl";
    internal const string ShowBackButtonName = "showBackButton";
    internal const string SaveWhileTypingName = "saveWhileTyping";
    internal const string DataModelBindingsName = "dataModelBindings";
    internal const string TextResourceBindingsName = "textResourceBindings";

    // The grids inside a grid, for the label, the input and the validation messages of a component. v8 does not read
    // the last, which a page written for a later app frontend can have.
    internal static readonly string[] InnerGridNames = ["labelGrid", "innerGrid", "validationGrid"];

    private readonly FormsLayoutDocument _document;

    /// <summary>A parser of the components of a document.</summary>
    public V8LayoutParser(FormsLayoutDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        _document = document;
    }

    /// <summary>Parses one component, or says what is wrong with it and where.</summary>
    public bool TryParse(
        LayoutComponentEntry component,
        [NotNullWhen(true)] out V8LayoutComponent? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(component, nameof(component));
        if (!ReferenceEquals(component.Document, _document))
        {
            throw new ArgumentException("The component is not from the document this parser reads.", nameof(component));
        }

        value = null;
        if (component.Node.Type != NanoJsonType.Object)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, component.Path, component.Range);
            return false;
        }

        if (
            !TryReadText(component, IdName, required: true, out string? id, out problem)
            || !TryReadText(component, TypeName, required: true, out string? type, out problem)
            || !TryReadGrid(component, out V8Grid? grid, out problem)
        )
        {
            return false;
        }

        // Required, so neither is null here.
        var common = new V8LayoutComponent(id ?? string.Empty, type ?? string.Empty, grid);
        switch (common.Type)
        {
            case V8Header.OldType or V8Header.NewType:
                if (!TryReadText(component, SizeName, required: false, out string? size, out problem))
                {
                    return false;
                }

                value = new V8Header(common, size);
                break;
            case V8Datepicker.ComponentType:
                if (
                    !TryReadBool(component, TimeStampName, out bool? timeStamp, out problem)
                    || !TryReadText(component, FormatName, required: false, out string? format, out problem)
                )
                {
                    return false;
                }

                value = new V8Datepicker(common, timeStamp, format);
                break;
            case V8NavigationButtons.ComponentType:
                if (!TryReadBool(component, ShowBackButtonName, out bool? showBackButton, out problem))
                {
                    return false;
                }

                value = new V8NavigationButtons(common, showBackButton);
                break;
            case "Input" or "TextArea" or "Address":
                if (!TryReadSaveWhileTyping(component, out bool? saveWhileTyping, out problem))
                {
                    return false;
                }

                value = new V8TypingComponent(common, saveWhileTyping);
                break;
            case V8OrganisationLookup.OldType or V8OrganisationLookup.NewType:
                if (
                    !TryReadNames(
                        component,
                        DataModelBindingsName,
                        out ValueList<string> organisationBindings,
                        out problem
                    )
                )
                {
                    return false;
                }

                value = new V8OrganisationLookup(common, organisationBindings);
                break;
            case V8PersonLookup.ComponentType:
                if (!TryReadNames(component, DataModelBindingsName, out ValueList<string> personBindings, out problem))
                {
                    return false;
                }

                value = new V8PersonLookup(common, personBindings);
                break;
            case V8RepeatingGroup.ComponentType:
                if (!TryReadNames(component, TextResourceBindingsName, out ValueList<string> texts, out problem))
                {
                    return false;
                }

                value = new V8RepeatingGroup(common, texts);
                break;
            default:
                value = common;
                break;
        }

        problem = null;
        return true;
    }

    // The grid of a component, and whether it or a grid inside it has a width for the widest screens.
    private bool TryReadGrid(
        LayoutComponentEntry component,
        out V8Grid? grid,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        grid = null;
        string path = component.Path + "/" + GridName;
        if (!TryReadMember(component.Node, GridName, path, NanoJsonType.Object, out NanoJsonValue outer, out problem))
        {
            return false;
        }

        if (outer.Type == NanoJsonType.Undefined)
        {
            return true;
        }

        if (!TryReadMember(outer, XlName, path + "/" + XlName, null, out NanoJsonValue xl, out problem))
        {
            return false;
        }

        bool hasXl = xl.Type != NanoJsonType.Undefined;
        foreach (string name in InnerGridNames)
        {
            if (
                !TryReadMember(
                    outer,
                    name,
                    path + "/" + name,
                    NanoJsonType.Object,
                    out NanoJsonValue inner,
                    out problem
                )
            )
            {
                return false;
            }

            if (
                !TryReadMember(
                    inner,
                    XlName,
                    path + "/" + name + "/" + XlName,
                    null,
                    out NanoJsonValue innerXl,
                    out problem
                )
            )
            {
                return false;
            }

            hasXl |= innerXl.Type != NanoJsonType.Undefined;
        }

        grid = new V8Grid(hasXl);
        return true;
    }

    // What a container has under a name, of a type or of any type when none is given. Undefined when it is not
    // written, or written as null.
    private bool TryReadMember(
        NanoJsonValue container,
        string name,
        string path,
        NanoJsonType? type,
        out NanoJsonValue value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        value = default;
        problem = null;
        int count = AppFileJson.Find(container, name, out NanoJsonProperty written, exactCase: true);
        if (count > 1)
        {
            problem = new AppFileProblem(AppFileProblemKind.Repeated, path, _document.Range(written.Value));
            return false;
        }

        if (count == 0 || written.Value.Type == NanoJsonType.Null)
        {
            return true;
        }

        if (type is not null && written.Value.Type != type)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, path, _document.Range(written.Value));
            return false;
        }

        value = written.Value;
        return true;
    }

    // Whether what is typed is saved while it is typed, when that is written as true or false. A number is how long to
    // wait, which v9 reads as it is.
    private bool TryReadSaveWhileTyping(
        LayoutComponentEntry component,
        out bool? saveWhileTyping,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        saveWhileTyping = null;
        string path = component.Path + "/" + SaveWhileTypingName;
        if (!TryReadMember(component.Node, SaveWhileTypingName, path, null, out NanoJsonValue written, out problem))
        {
            return false;
        }

        switch (written.Type)
        {
            case NanoJsonType.Boolean:
                saveWhileTyping = written.GetBool();
                return true;
            case NanoJsonType.Undefined or NanoJsonType.Number:
                return true;
            default:
                problem = new AppFileProblem(AppFileProblemKind.WrongType, path, _document.Range(written));
                return false;
        }
    }

    // The names of what an object under a name has, in the order they are written. Empty when it is not written.
    private bool TryReadNames(
        LayoutComponentEntry component,
        string name,
        out ValueList<string> names,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        names = [];
        string path = component.Path + "/" + name;
        if (!TryReadMember(component.Node, name, path, NanoJsonType.Object, out NanoJsonValue written, out problem))
        {
            return false;
        }

        if (written.Type == NanoJsonType.Undefined)
        {
            return true;
        }

        var read = new List<string>();
        foreach (NanoJsonProperty property in written.EnumerateObject())
        {
            string each = property.Name;
            if (read.Contains(each))
            {
                problem = new AppFileProblem(
                    AppFileProblemKind.Repeated,
                    path + "/" + each,
                    _document.Range(property.Value)
                );
                return false;
            }

            read.Add(each);
        }

        names = [.. read];
        return true;
    }

    // The true or false a component has under a name. Null when it has none there.
    private bool TryReadBool(
        LayoutComponentEntry component,
        string name,
        out bool? flag,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        bool read = TryReadMember(
            component.Node,
            name,
            component.Path + "/" + name,
            NanoJsonType.Boolean,
            out NanoJsonValue written,
            out problem
        );
        flag = written.Type == NanoJsonType.Boolean ? written.GetBool() : null;
        return read;
    }

    // The text a component has under a name. Null when it has none there and may be without it.
    private bool TryReadText(
        LayoutComponentEntry component,
        string name,
        bool required,
        out string? text,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        string path = component.Path + "/" + name;
        if (
            !AppFileJson.TryReadString(
                component.Node,
                name,
                out text,
                out AppFileProblemKind wrong,
                out NanoJsonValue at,
                exactCase: true
            )
        )
        {
            problem = new AppFileProblem(wrong, path, _document.Range(at));
            return false;
        }

        if (required && (text is null || text.Length == 0))
        {
            problem = new AppFileProblem(AppFileProblemKind.Missing, path, component.Range);
            return false;
        }

        problem = null;
        return true;
    }
}

/// <summary>
/// A component of a layout page as the app frontend of a v8 app reads it: valid, as <see cref="V8LayoutParser"/> gave
/// it. A component of a type with more to read is a record of that type.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
record V8LayoutComponent
{
    internal V8LayoutComponent(string id, string type, V8Grid? grid)
    {
        Id = id;
        Type = type;
        Grid = grid;
    }

    /// <summary>The id of the component, which other components and expressions refer to it by.</summary>
    public string Id { get; }

    /// <summary>The type of the component, which says what the app frontend shows it as.</summary>
    public string Type { get; }

    /// <summary>How wide the component is on screens of each size, or <c>null</c> when that is not written.</summary>
    public V8Grid? Grid { get; }
}

/// <summary>
/// How wide a component, its label and its input are on screens of each size, in twelfths of the width of the page.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8Grid
{
    internal V8Grid(bool hasXl)
    {
        HasXl = hasXl;
    }

    /// <summary>
    /// Whether the grid, or a grid inside it, gives a width for the widest screens (<c>xl</c>). v9 has no such size:
    /// its widest is that of large screens (<c>lg</c>), and it gives that width to the widest screens too.
    /// </summary>
    public bool HasXl { get; }
}

/// <summary>
/// A heading. It is written with the type <c>Header</c>, and in newer versions of the app frontend with
/// <c>Heading</c>, which is all that v9 knows.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8Header : V8LayoutComponent
{
    /// <summary>The type that v9 does not know.</summary>
    public const string OldType = "Header";

    /// <summary>The type that v9 knows.</summary>
    public const string NewType = "Heading";

    /// <summary>The size a heading without a size is shown at.</summary>
    public const string DefaultSize = "S";

    internal V8Header(V8LayoutComponent component, string? size)
        : base(component)
    {
        Size = size;
    }

    /// <summary>The size the heading is shown at, or <c>null</c> for <see cref="DefaultSize"/>.</summary>
    public string? Size { get; }
}

/// <summary>
/// A date picker. v8 stores the time with the date unless it is told not to, and reads a format written with the
/// tokens of Moment.js as well as with those of Unicode.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8Datepicker : V8LayoutComponent
{
    /// <summary>The type of a date picker.</summary>
    public const string ComponentType = "Datepicker";

    internal V8Datepicker(V8LayoutComponent component, bool? timeStamp, string? format)
        : base(component)
    {
        TimeStamp = timeStamp;
        Format = format;
    }

    /// <summary>
    /// Whether the time is stored with the date, or <c>null</c> when that is not written, and the time is stored.
    /// </summary>
    public bool? TimeStamp { get; }

    /// <summary>The format the date is shown and typed in, or <c>null</c> for that of the person's language.</summary>
    public string? Format { get; }
}

/// <summary>The buttons that go to the next page and the one before. v8 shows the back button only when told to.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8NavigationButtons : V8LayoutComponent
{
    /// <summary>The type of navigation buttons.</summary>
    public const string ComponentType = "NavigationButtons";

    internal V8NavigationButtons(V8LayoutComponent component, bool? showBackButton)
        : base(component)
    {
        ShowBackButton = showBackButton;
    }

    /// <summary>Whether the back button is shown, or <c>null</c> when that is not written, and it is not.</summary>
    public bool? ShowBackButton { get; }
}

/// <summary>
/// A component a person types into: <c>Input</c>, <c>TextArea</c> or <c>Address</c>. v8 can be told to save what is
/// typed while it is typed, or not to, and how long to wait before it does.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8TypingComponent : V8LayoutComponent
{
    internal V8TypingComponent(V8LayoutComponent component, bool? saveWhileTyping)
        : base(component)
    {
        SaveWhileTyping = saveWhileTyping;
    }

    /// <summary>
    /// Whether what is typed is saved while it is typed, when that is written as <c>true</c> or <c>false</c>. It is
    /// <c>null</c> when nothing is written, and when how long to wait is: then it is saved while it is typed.
    /// </summary>
    public bool? SaveWhileTyping { get; }
}

/// <summary>
/// A lookup of an organisation by its number. v8 knows it by the type <c>OrganisationLookup</c> and its data model
/// bindings by names in snake case, and v9 knows it by <c>OrganizationLookup</c> and its bindings by names in camel
/// case. A page written for a test version of v9 spells the type and the bindings with a z, and the bindings in snake
/// case.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8OrganisationLookup : V8LayoutComponent
{
    /// <summary>The type that v9 does not know.</summary>
    public const string OldType = "OrganisationLookup";

    /// <summary>The type that v9 knows.</summary>
    public const string NewType = "OrganizationLookup";

    internal V8OrganisationLookup(V8LayoutComponent component, ValueList<string> dataModelBindingNames)
        : base(component)
    {
        DataModelBindingNames = dataModelBindingNames;
    }

    /// <summary>The names of its data model bindings, in the order they are written.</summary>
    public ValueList<string> DataModelBindingNames { get; }
}

/// <summary>
/// A lookup of a person by their national identity number. v8 knows its data model bindings by names in snake case,
/// and v9 by names in camel case.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8PersonLookup : V8LayoutComponent
{
    /// <summary>The type of a person lookup.</summary>
    public const string ComponentType = "PersonLookup";

    internal V8PersonLookup(V8LayoutComponent component, ValueList<string> dataModelBindingNames)
        : base(component)
    {
        DataModelBindingNames = dataModelBindingNames;
    }

    /// <summary>The names of its data model bindings, in the order they are written.</summary>
    public ValueList<string> DataModelBindingNames { get; }
}

/// <summary>
/// A group of components that is repeated for each item of a list. v8 knows the texts of its buttons by names in
/// snake case, and v9 by names in camel case.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8RepeatingGroup : V8LayoutComponent
{
    /// <summary>The type of a repeating group.</summary>
    public const string ComponentType = "RepeatingGroup";

    internal V8RepeatingGroup(V8LayoutComponent component, ValueList<string> textResourceBindingNames)
        : base(component)
    {
        TextResourceBindingNames = textResourceBindingNames;
    }

    /// <summary>The names of its text resource bindings, in the order they are written.</summary>
    public ValueList<string> TextResourceBindingNames { get; }
}
