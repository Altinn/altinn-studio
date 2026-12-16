using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Parses the settings of a folder of pages of a <see cref="FormsUiSettingsDocument"/> as a v9 app reads them: what
/// the folder is for. It either parses into a valid <see cref="V9UiSettings"/> or gives an
/// <see cref="AppFileProblem"/>.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V9UiSettingsParser
{
    internal const string DefaultDataTypeName = "defaultDataType";
    internal const string TypeName = "type";
    internal const string SchemaName = "$schema";
    internal const string PagesName = "pages";
    internal const string OrderName = "order";
    internal const string GroupsName = "groups";
    internal const string PdfLayoutNameKey = "pdfLayoutName";
    internal const string HideAppNameInPdfKey = "hideAppNameInPdf";

    private readonly FormsUiSettingsDocument _document;

    /// <summary>A parser of the settings of a document.</summary>
    public V9UiSettingsParser(FormsUiSettingsDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        _document = document;
    }

    /// <summary>Parses what the folder is for, or says what is wrong with it and where.</summary>
    public bool TryParse([NotNullWhen(true)] out V9UiSettings? value, [NotNullWhen(false)] out AppFileProblem? problem)
    {
        value = null;
        if (
            !TryReadText(DefaultDataTypeName, out string? dataType, out problem)
            || !TryReadText(TypeName, out string? type, out problem)
        )
        {
            return false;
        }

        value = new V9UiSettings(dataType, type, ReadSchema());
        return true;
    }

    private string? ReadSchema() =>
        AppFileJson.TryReadString(_document.Root, SchemaName, out string? schema, out _, out _, exactCase: true)
            ? schema
            : null;

    /// <summary>
    /// Parses the <c>pages</c> section of a folder's <c>Settings.json</c> (page order, page groups and
    /// <c>pdfLayoutName</c>), or says what is wrong with it and where. Gives <c>null</c> when <c>pages</c> is absent
    /// or <c>null</c>.
    /// </summary>
    public bool TryParsePages(out V9UiPages? value, [NotNullWhen(false)] out AppFileProblem? problem)
    {
        value = null;
        problem = null;
        int count = AppFileJson.Find(_document.Root, PagesName, out NanoJsonProperty pagesProperty, exactCase: true);
        if (count > 1)
        {
            problem = new AppFileProblem(
                AppFileProblemKind.Repeated,
                "/" + PagesName,
                _document.Range(pagesProperty.Value)
            );
            return false;
        }

        if (count == 0 || pagesProperty.Value.Type == NanoJsonType.Null)
        {
            return true;
        }

        if (pagesProperty.Value.Type != NanoJsonType.Object)
        {
            problem = new AppFileProblem(
                AppFileProblemKind.WrongType,
                "/" + PagesName,
                _document.Range(pagesProperty.Value)
            );
            return false;
        }

        NanoJsonValue pages = pagesProperty.Value;
        if (
            !TryReadStringList(
                pages,
                OrderName,
                "/" + PagesName + "/" + OrderName,
                out ValueList<string>? order,
                out problem
            ) || !TryReadGroups(pages, out ValueList<ValueList<string>>? groups, out problem)
        )
        {
            return false;
        }

        if (
            !AppFileJson.TryReadString(
                pages,
                PdfLayoutNameKey,
                out string? pdfLayoutName,
                out AppFileProblemKind wrong,
                out NanoJsonValue at,
                exactCase: true
            )
        )
        {
            problem = new AppFileProblem(wrong, "/" + PagesName + "/" + PdfLayoutNameKey, _document.Range(at));
            return false;
        }

        FormsExpression? hideAppNameInPdf = null;
        int hideCount = AppFileJson.Find(
            pages,
            HideAppNameInPdfKey,
            out NanoJsonProperty hideProperty,
            exactCase: true
        );
        if (hideCount == 1 && hideProperty.Value.Type != NanoJsonType.Null)
        {
            hideAppNameInPdf = FormsExpression.Read(hideProperty.Value);
        }

        value = new V9UiPages(order ?? [], order is not null, groups, pdfLayoutName, hideAppNameInPdf);
        return true;
    }

    private bool TryReadGroups(
        NanoJsonValue pages,
        out ValueList<ValueList<string>>? groups,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        groups = null;
        problem = null;
        string path = "/" + PagesName + "/" + GroupsName;
        int count = AppFileJson.Find(pages, GroupsName, out NanoJsonProperty property, exactCase: true);
        if (count > 1)
        {
            problem = new AppFileProblem(AppFileProblemKind.Repeated, path, _document.Range(property.Value));
            return false;
        }

        if (count == 0 || property.Value.Type == NanoJsonType.Null)
        {
            return true;
        }

        if (property.Value.Type != NanoJsonType.Array)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, path, _document.Range(property.Value));
            return false;
        }

        var read = new ValueList<string>[property.Value.Count];
        int index = 0;
        foreach (NanoJsonValue item in property.Value.EnumerateArray())
        {
            string itemPath = path + "/" + index;
            if (item.Type != NanoJsonType.Object)
            {
                problem = new AppFileProblem(AppFileProblemKind.WrongType, itemPath, _document.Range(item));
                return false;
            }

            if (
                !TryReadStringList(
                    item,
                    OrderName,
                    itemPath + "/" + OrderName,
                    out ValueList<string>? groupOrder,
                    out problem
                )
            )
            {
                return false;
            }

            read[index++] = groupOrder ?? [];
        }

        groups = new ValueList<ValueList<string>>(read);
        return true;
    }

    private bool TryReadStringList(
        NanoJsonValue container,
        string name,
        string path,
        out ValueList<string>? list,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        list = null;
        problem = null;
        int count = AppFileJson.Find(container, name, out NanoJsonProperty property, exactCase: true);
        if (count > 1)
        {
            problem = new AppFileProblem(AppFileProblemKind.Repeated, path, _document.Range(property.Value));
            return false;
        }

        if (count == 0 || property.Value.Type == NanoJsonType.Null)
        {
            return true;
        }

        if (property.Value.Type != NanoJsonType.Array)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, path, _document.Range(property.Value));
            return false;
        }

        var items = new string[property.Value.Count];
        int index = 0;
        foreach (NanoJsonValue item in property.Value.EnumerateArray())
        {
            if (!item.TryGetString(out string text))
            {
                problem = new AppFileProblem(AppFileProblemKind.WrongType, path + "/" + index, _document.Range(item));
                return false;
            }

            items[index++] = text;
        }

        list = new ValueList<string>(items);
        return true;
    }

    /// <summary>
    /// Parses <c>pages.validationOnNavigation</c> in a task folder's <c>Settings.json</c>. Returns <c>null</c> when
    /// absent, or an <see cref="AppFileProblem"/> when written with an invalid shape, page scope, or category.
    /// </summary>
    public bool TryParsePagesValidationOnNavigation(
        out V9NavigationValidation? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        value = null;
        problem = null;
        int count = AppFileJson.Find(_document.Root, PagesName, out NanoJsonProperty pages, exactCase: true);
        if (count != 1 || pages.Value.Type != NanoJsonType.Object)
        {
            return true;
        }

        return V9NavigationValidation.TryRead(
            pages.Value,
            "/" + PagesName + "/" + V9NavigationValidation.ValidationOnNavigationName,
            _document.Range,
            out value,
            out problem
        );
    }

    /// <summary>
    /// Parses top-level <c>validationOnNavigation</c> in global <c>App/ui/Settings.json</c>. Returns <c>null</c> when
    /// absent, or an <see cref="AppFileProblem"/> when written with an invalid shape, page scope, or category.
    /// </summary>
    public bool TryParseGlobalValidationOnNavigation(
        out V9NavigationValidation? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    ) =>
        V9NavigationValidation.TryRead(
            _document.Root,
            "/" + V9NavigationValidation.ValidationOnNavigationName,
            _document.Range,
            out value,
            out problem
        );

    /// <summary>
    /// Parses the validation types shown by <c>pages.validationOnNavigation</c> in a folder's <c>Settings.json</c>,
    /// preserving the list as written so it can be edited. Returns <c>null</c> when absent.
    /// </summary>
    public bool TryParsePagesShownValidations(
        out V8ShownValidations? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        value = null;
        problem = null;
        int count = AppFileJson.Find(_document.Root, PagesName, out NanoJsonProperty pages, exactCase: true);
        if (count > 1)
        {
            problem = new AppFileProblem(AppFileProblemKind.Repeated, "/" + PagesName, _document.Range(pages.Value));
            return false;
        }

        if (count == 0 || pages.Value.Type == NanoJsonType.Null)
        {
            return true;
        }

        if (pages.Value.Type != NanoJsonType.Object)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, "/" + PagesName, _document.Range(pages.Value));
            return false;
        }

        return V8ShownValidations.TryReadPageValidation(
            _document,
            _document.Range,
            pages.Value,
            V9NavigationValidation.ValidationOnNavigationName,
            "/" + PagesName,
            out value,
            out problem
        );
    }

    /// <summary>
    /// Parses the validation types shown by top-level <c>validationOnNavigation</c> in global
    /// <c>App/ui/Settings.json</c>, preserving the list as written so it can be edited. Returns <c>null</c> when
    /// absent.
    /// </summary>
    public bool TryParseGlobalShownValidations(
        out V8ShownValidations? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    ) =>
        V8ShownValidations.TryReadPageValidation(
            _document,
            _document.Range,
            _document.Root,
            V9NavigationValidation.ValidationOnNavigationName,
            string.Empty,
            out value,
            out problem
        );

    private bool TryReadText(string name, out string? text, [NotNullWhen(false)] out AppFileProblem? problem)
    {
        if (
            !AppFileJson.TryReadString(
                _document.Root,
                name,
                out text,
                out AppFileProblemKind wrong,
                out NanoJsonValue at,
                exactCase: false
            )
        )
        {
            problem = new AppFileProblem(wrong, "/" + name, _document.Range(at));
            return false;
        }

        problem = null;
        return true;
    }
}

/// <summary>
/// What a folder of pages of a v9 app is for, as <see cref="V9UiSettingsParser"/> gave it from its
/// <c>Settings.json</c>.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V9UiSettings
{
    internal V9UiSettings(string? defaultDataType, string? type, string? schema = null)
    {
        DefaultDataType = defaultDataType;
        Type = type;
        Schema = schema;
    }

    /// <summary>The data type the pages fill in, or <c>null</c> when none is written.</summary>
    public string? DefaultDataType { get; }

    /// <summary>
    /// What kind of pages the folder has, such as <c>subform</c>, or <c>null</c> when none is written: the pages of
    /// the task the folder is named for.
    /// </summary>
    public string? Type { get; }

    /// <summary>The <c>$schema</c> URI written in the settings, or <c>null</c> when absent or not a single string.</summary>
    public string? Schema { get; }
}

/// <summary>
/// The <c>pages</c> section of a folder's <c>Settings.json</c>, as <see cref="V9UiSettingsParser.TryParsePages"/> gave
/// it.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V9UiPages
{
    internal V9UiPages(
        ValueList<string> order,
        bool hasOrder,
        ValueList<ValueList<string>>? groups,
        string? pdfLayoutName,
        FormsExpression? hideAppNameInPdf = null
    )
    {
        Order = order;
        HasOrder = hasOrder;
        Groups = groups;
        PdfLayoutName = pdfLayoutName;
        HideAppNameInPdf = hideAppNameInPdf;
    }

    /// <summary>The page names listed in <c>pages.order</c>, or empty when none is written.</summary>
    public ValueList<string> Order { get; }

    /// <summary>Whether <c>pages.order</c> is written as an array.</summary>
    public bool HasOrder { get; }

    /// <summary>
    /// The page order of each group in <c>pages.groups</c>, or <c>null</c> when <c>pages.groups</c> is absent or
    /// <c>null</c>.
    /// </summary>
    public ValueList<ValueList<string>>? Groups { get; }

    /// <summary>
    /// The pages in the order the app frontend shows them: <c>pages.order</c>, or else the orders of the groups one
    /// after another. <c>null</c> when neither is written.
    /// </summary>
    public ValueList<string>? InOrder
    {
        get
        {
            if (HasOrder)
            {
                return Order;
            }

            if (Groups is not { } groups)
            {
                return null;
            }

            var pages = new List<string>();
            foreach (ValueList<string> group in groups)
            {
                pages.AddRange(group);
            }

            return new ValueList<string>(pages.ToArray());
        }
    }

    /// <summary>The custom PDF layout named by <c>pages.pdfLayoutName</c>, or <c>null</c> when absent or <c>null</c>.</summary>
    public string? PdfLayoutName { get; }

    /// <summary>The <c>pages.hideAppNameInPdf</c> boolean or expression, or <c>null</c> when absent.</summary>
    public FormsExpression? HideAppNameInPdf { get; }
}
