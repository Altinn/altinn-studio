using System;
using System.Collections.Generic;
using System.Linq;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>Writes the schema and page order shared by frontend 4 and its successor.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class FormsPageSettingsWriter(AppFileEdit edit)
{
    private FormsUiSettingsDocument Document =>
        edit.Document as FormsUiSettingsDocument ?? throw new InvalidOperationException("Expected UI settings.");

    /// <summary>Sets the page names in <c>pages.order</c>, adding <c>pages</c> when it is absent.</summary>
    public void SetPageOrder(IEnumerable<string> pages)
    {
        SerializationCompat.ThrowIfNull(pages, nameof(pages));
        string json = "[" + string.Join(", ", pages.Select(NanoJsonEdit.Quote)) + "]";
        switch (AppFileJson.Find(Document.Root, "pages", out NanoJsonProperty section, exactCase: true))
        {
            case 0:
                edit.Json.Add(Document.Root, "pages", "{ \"order\": " + json + " }");
                return;
            case 1 when section.Value.Type == NanoJsonType.Object:
                break;
            case 1:
                throw new InvalidOperationException("'pages' is not a JSON object.");
            default:
                throw new InvalidOperationException("'pages' is written more than once.");
        }

        switch (AppFileJson.Find(section.Value, "order", out NanoJsonProperty order, exactCase: true))
        {
            case 0:
                edit.Json.Add(section.Value, "order", json);
                break;
            case 1:
                edit.Json.Replace(order.Value, json);
                break;
            default:
                throw new InvalidOperationException("'order' is written more than once.");
        }
    }

    /// <summary>Sets the <c>$schema</c> URI of the settings file.</summary>
    public void SetSchema(string schema)
    {
        SerializationCompat.ThrowIfNull(schema, nameof(schema));
        string json = NanoJsonEdit.Quote(schema);
        switch (AppFileJson.Find(Document.Root, "$schema", out NanoJsonProperty written, exactCase: true))
        {
            case 0:
                edit.Json.Add(Document.Root, "$schema", json);
                break;
            case 1:
                edit.Json.Replace(written.Value, json);
                break;
            default:
                throw new InvalidOperationException("'$schema' is written more than once.");
        }
    }
}
