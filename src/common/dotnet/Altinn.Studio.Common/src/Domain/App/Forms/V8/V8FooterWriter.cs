using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>Writes the links shown in a frontend 4 footer.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class V8FooterWriter
{
    /// <summary>The default footer, with the built-in accessibility link.</summary>
    public static TextContent Default { get; } =
        TextContent.From(
            """
            {
              "$schema": "https://altinncdn.no/schemas/json/layout/footer.schema.v1.json",
              "footer": [
                {
                  "type": "Link",
                  "icon": "information",
                  "title": "general.accessibility",
                  "target": "general.accessibility_url"
                }
              ]
            }
            """
        );

    /// <summary>Sets the URL or text resource of a link.</summary>
    public static void SetTarget(AppFileEdit edit, V8FooterLink link, string target)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        SerializationCompat.ThrowIfNull(link, nameof(link));
        if (!ReferenceEquals(edit.Document, link.Document))
            throw new ArgumentException("The link belongs to another footer.", nameof(link));
        edit.Json.Replace(link.Value, NanoJsonEdit.Quote(target));
    }
}
