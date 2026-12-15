using System;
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
        )
        {
            return false;
        }

        // Required, so neither is null here.
        id ??= string.Empty;
        type ??= string.Empty;
        if (type is V8Header.OldType or V8Header.NewType)
        {
            if (!TryReadText(component, SizeName, required: false, out string? size, out problem))
            {
                return false;
            }

            value = new V8Header(id, type, size);
        }
        else
        {
            value = new V8LayoutComponent(id, type);
        }

        problem = null;
        return true;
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
    internal V8LayoutComponent(string id, string type)
    {
        Id = id;
        Type = type;
    }

    /// <summary>The id of the component, which other components and expressions refer to it by.</summary>
    public string Id { get; }

    /// <summary>The type of the component, which says what the app frontend shows it as.</summary>
    public string Type { get; }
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

    internal V8Header(string id, string type, string? size)
        : base(id, type)
    {
        Size = size;
    }

    /// <summary>The size the heading is shown at, or <c>null</c> for <see cref="DefaultSize"/>.</summary>
    public string? Size { get; }
}
