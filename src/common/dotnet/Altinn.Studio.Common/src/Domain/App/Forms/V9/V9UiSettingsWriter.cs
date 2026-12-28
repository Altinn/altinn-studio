using System;
using System.Collections.Generic;
using System.Linq;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Writes the settings of a folder of pages of a v9 app into an <see cref="AppFileEdit"/> of a
/// <see cref="FormsUiSettingsDocument"/>. Everything it does not change stays as written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V9UiSettingsWriter
{
    private readonly AppFileEdit _edit;

    /// <summary>A writer into the changes of one document.</summary>
    public V9UiSettingsWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
    }

    private FormsUiSettingsDocument Document =>
        _edit.Document as FormsUiSettingsDocument
        ?? throw new InvalidOperationException("The changes are not to the settings of a folder of pages.");

    /// <summary>Sets the data type the pages of the folder fill in.</summary>
    public void SetDefaultDataType(string dataType) => Set(V9UiSettingsParser.DefaultDataTypeName, dataType);

    /// <summary>Sets what kind of pages the folder has, such as <c>subform</c>.</summary>
    public void SetType(string type) => Set(V9UiSettingsParser.TypeName, type);

    /// <summary>Sets the page names in <c>pages.order</c>, adding <c>pages</c> when it is absent.</summary>
    public void SetPageOrder(IEnumerable<string> pages) => new FormsPageSettingsWriter(_edit).SetPageOrder(pages);

    /// <summary>Sets the <c>$schema</c> URI of the settings file.</summary>
    public void SetSchema(string schema) => new FormsPageSettingsWriter(_edit).SetSchema(schema);

    /// <summary>Sets <c>pages.pdfLayoutName</c> (and optional <c>pages.hideAppNameInPdf</c>) along with <c>pages.order</c>.</summary>
    public void SetPdfPages(string pdfLayoutName, IEnumerable<string> order, FormsExpression? hideAppNameInPdf = null)
    {
        SerializationCompat.ThrowIfNull(pdfLayoutName, nameof(pdfLayoutName));
        SerializationCompat.ThrowIfNull(order, nameof(order));
        string orderJson = "[" + string.Join(", ", order.Select(NanoJsonEdit.Quote)) + "]";
        string hidePart = hideAppNameInPdf is null
            ? string.Empty
            : ",\n  " + NanoJsonEdit.Quote(V9UiSettingsParser.HideAppNameInPdfKey) + ": " + hideAppNameInPdf.ToJson();
        string pagesJson =
            "{\n  "
            + NanoJsonEdit.Quote(V9UiSettingsParser.PdfLayoutNameKey)
            + ": "
            + NanoJsonEdit.Quote(pdfLayoutName)
            + ",\n  "
            + NanoJsonEdit.Quote(V9UiSettingsParser.OrderName)
            + ": "
            + orderJson
            + hidePart
            + "\n}";
        AppFileJson.Set(_edit, Document.Root, V9UiSettingsParser.PagesName, pagesJson, exactCase: true);
    }

    /// <summary>Removes <c>pages.groups</c> from the settings, when written.</summary>
    public bool RemovePageGroups() => RemoveFromPages(V9UiSettingsParser.GroupsName);

    /// <summary>Removes <c>pages.pdfLayoutName</c> from the settings, when written.</summary>
    public bool RemovePdfLayoutName() => RemoveFromPages(V9UiSettingsParser.PdfLayoutNameKey);

    /// <summary>Says which types of validation a place of the settings shows, in the order given.</summary>
    public void SetShownValidations(V8ShownValidations shown, IEnumerable<string> types) =>
        _edit.SetShownValidations(shown, types);

    private bool RemoveFromPages(string name)
    {
        var pages = AppFileJson.SingleOrMissing(Document.Root, V9UiSettingsParser.PagesName, exactCase: true).Value;
        return pages.Type == NanoJsonType.Object && AppFileJson.Remove(_edit, pages, name, exactCase: true);
    }

    private void Set(string name, string value)
    {
        SerializationCompat.ThrowIfNull(value, nameof(value));
        string json = NanoJsonEdit.Quote(value);
        switch (AppFileJson.Find(Document.Root, name, out NanoJsonProperty written, exactCase: false))
        {
            case 0:
                _edit.Json.Add(Document.Root, name, json);
                break;
            case 1:
                _edit.Json.Replace(written.Value, json);
                break;
            default:
                throw new InvalidOperationException(
                    $"'{name}' is written more than once, so the settings did not parse."
                );
        }
    }
}
