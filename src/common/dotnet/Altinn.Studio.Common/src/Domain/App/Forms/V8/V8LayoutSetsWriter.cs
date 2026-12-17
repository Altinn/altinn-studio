using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>Writes layout sets that bind a form to its data type and task.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class V8LayoutSetsWriter
{
    /// <summary>Adds a layout set after the other declarations.</summary>
    public static void AddSet(AppFileEdit edit, string id, string dataType, string task)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        if (edit.Document is not FormsLayoutSetsDocument document || !document.HasSets)
            throw new InvalidOperationException("Expected a layout sets file with a sets array.");
        var value =
            $$"""{"id":{{NanoJsonEdit.Quote(id)}},"dataType":{{NanoJsonEdit.Quote(dataType)}},"tasks":[{{NanoJsonEdit.Quote(task)}}]}""";
        edit.Json.AddItem(document.Root.GetProperty(FormsLayoutSetsDocument.SetsName), value);
    }
}
