using System;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A list of the types of validation a place on a layout page or in UI settings shows, such as <c>Schema</c> and
/// <c>Required</c>. v8 shows input that cannot be saved, such as letters in a number field, as a validation of the
/// schema. v9 has a type of its own for it, <c>Invalid</c>, and shows it only where that is listed.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8ShownValidations
{
    /// <summary>The validations of the data model's schema.</summary>
    public const string Schema = "Schema";

    /// <summary>The type v9 shows input that cannot be saved as.</summary>
    public const string Invalid = "Invalid";

    internal V8ShownValidations(
        IAppDocument document,
        NanoJsonValue list,
        TextRange range,
        ValueList<string> types,
        string? page = null
    )
    {
        Document = document;
        List = list;
        Range = range;
        Types = types;
        Page = page;
    }

    /// <summary>Where the list is written in the text of the file.</summary>
    public TextRange Range { get; }

    /// <summary>The types of validation shown, in the order they are written.</summary>
    public ValueList<string> Types { get; }

    /// <summary>
    /// The <c>page</c> scope written on the enclosing navigation validation object, or <c>null</c> when omitted or
    /// when the list is written directly without a page scope.
    /// </summary>
    public string? Page { get; }

    internal IAppDocument Document { get; }

    internal NanoJsonValue List { get; }

    // The validations a page validation object shows under show. Null when the container has none under the name, or
    // one without that list.
    internal static bool TryReadPageValidation(
        IAppDocument document,
        Func<NanoJsonValue, TextRange> rangeOf,
        NanoJsonValue container,
        string name,
        string path,
        out V8ShownValidations? shown,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        shown = null;
        path += "/" + name;
        if (
            !JsonObjectFile.TryReadMember(
                rangeOf,
                container,
                name,
                path,
                NanoJsonType.Object,
                exactCase: true,
                out NanoJsonValue validation,
                out problem
            )
        )
        {
            return false;
        }

        string? page = null;
        if (validation.Type == NanoJsonType.Object)
        {
            if (
                !JsonObjectFile.TryReadMember(
                    rangeOf,
                    validation,
                    V8LayoutParser.PageName,
                    path + "/" + V8LayoutParser.PageName,
                    NanoJsonType.String,
                    exactCase: true,
                    out NanoJsonValue pageValue,
                    out problem
                )
            )
            {
                return false;
            }

            page = pageValue.TryGetString(out string pageText) ? pageText : null;
        }

        return TryReadShown(document, rangeOf, validation, V8LayoutParser.ShowName, path, out shown, out problem, page);
    }

    // The validations a list under a name says to show, each by the name of its type. Null when there is none.
    internal static bool TryReadShown(
        IAppDocument document,
        Func<NanoJsonValue, TextRange> rangeOf,
        NanoJsonValue container,
        string name,
        string path,
        out V8ShownValidations? shown,
        [NotNullWhen(false)] out AppFileProblem? problem,
        string? page = null
    )
    {
        shown = null;
        path += "/" + name;
        if (
            !JsonObjectFile.TryReadMember(
                rangeOf,
                container,
                name,
                path,
                NanoJsonType.Array,
                exactCase: true,
                out NanoJsonValue list,
                out problem
            )
        )
        {
            return false;
        }

        if (list.Type == NanoJsonType.Undefined)
        {
            return true;
        }

        if (!JsonObjectFile.TryReadStrings(list, path, rangeOf, out var types, out problem))
            return false;
        shown = new V8ShownValidations(document, list, rangeOf(list), types, page);
        return true;
    }
}
