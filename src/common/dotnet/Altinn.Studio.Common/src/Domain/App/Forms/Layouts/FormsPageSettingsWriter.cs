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

        AppFileJson.Set(edit, section.Value, "order", json, exactCase: true);
    }

    /// <summary>Sets the <c>$schema</c> URI of the settings file.</summary>
    public void SetSchema(string schema)
    {
        SerializationCompat.ThrowIfNull(schema, nameof(schema));
        string json = NanoJsonEdit.Quote(schema);
        AppFileJson.Set(edit, Document.Root, "$schema", json, exactCase: true);
    }
}
