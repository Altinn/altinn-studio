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
    public void SetPageOrder(IEnumerable<string> pages)
    {
        SerializationCompat.ThrowIfNull(pages, nameof(pages));
        string json = "[" + string.Join(", ", pages.Select(NanoJsonEdit.Quote)) + "]";
        switch (
            AppFileJson.Find(Document.Root, V9UiSettingsParser.PagesName, out NanoJsonProperty section, exactCase: true)
        )
        {
            case 0:
                _edit.Json.Add(
                    Document.Root,
                    V9UiSettingsParser.PagesName,
                    "{ \"" + V9UiSettingsParser.OrderName + "\": " + json + " }"
                );
                return;
            case 1 when section.Value.Type == NanoJsonType.Object:
                break;
            case 1:
                throw new InvalidOperationException($"'{V9UiSettingsParser.PagesName}' is not a JSON object.");
            default:
                throw new InvalidOperationException($"'{V9UiSettingsParser.PagesName}' is written more than once.");
        }

        switch (
            AppFileJson.Find(section.Value, V9UiSettingsParser.OrderName, out NanoJsonProperty order, exactCase: true)
        )
        {
            case 0:
                _edit.Json.Add(section.Value, V9UiSettingsParser.OrderName, json);
                break;
            case 1:
                _edit.Json.Replace(order.Value, json);
                break;
            default:
                throw new InvalidOperationException($"'{V9UiSettingsParser.OrderName}' is written more than once.");
        }
    }

    /// <summary>Sets the <c>$schema</c> URI of the settings file.</summary>
    public void SetSchema(string schema)
    {
        SerializationCompat.ThrowIfNull(schema, nameof(schema));
        string json = NanoJsonEdit.Quote(schema);
        switch (
            AppFileJson.Find(
                Document.Root,
                V9UiSettingsParser.SchemaName,
                out NanoJsonProperty written,
                exactCase: true
            )
        )
        {
            case 0:
                _edit.Json.Add(Document.Root, V9UiSettingsParser.SchemaName, json);
                break;
            case 1:
                _edit.Json.Replace(written.Value, json);
                break;
            default:
                throw new InvalidOperationException($"'{V9UiSettingsParser.SchemaName}' is written more than once.");
        }
    }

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

        switch (
            AppFileJson.Find(Document.Root, V9UiSettingsParser.PagesName, out NanoJsonProperty section, exactCase: true)
        )
        {
            case 0:
                _edit.Json.Add(Document.Root, V9UiSettingsParser.PagesName, pagesJson);
                break;
            case 1:
                _edit.Json.Replace(section.Value, pagesJson);
                break;
            default:
                throw new InvalidOperationException($"'{V9UiSettingsParser.PagesName}' is written more than once.");
        }
    }

    /// <summary>Removes <c>pages.groups</c> from the settings, when written.</summary>
    public bool RemovePageGroups() => RemoveFromPages(V9UiSettingsParser.GroupsName);

    /// <summary>Removes <c>pages.pdfLayoutName</c> from the settings, when written.</summary>
    public bool RemovePdfLayoutName() => RemoveFromPages(V9UiSettingsParser.PdfLayoutNameKey);

    /// <summary>Says which types of validation a place of the settings shows, in the order given.</summary>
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

    private bool RemoveFromPages(string name)
    {
        switch (
            AppFileJson.Find(Document.Root, V9UiSettingsParser.PagesName, out NanoJsonProperty section, exactCase: true)
        )
        {
            case 0:
                return false;
            case 1 when section.Value.Type != NanoJsonType.Object:
                return false;
            case 1:
                break;
            default:
                throw new InvalidOperationException($"'{V9UiSettingsParser.PagesName}' is written more than once.");
        }

        switch (AppFileJson.Find(section.Value, name, out NanoJsonProperty written, exactCase: true))
        {
            case 0:
                return false;
            case 1:
                _edit.Json.Remove(section.Value, written);
                return true;
            default:
                throw new InvalidOperationException($"'{name}' is written more than once.");
        }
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
