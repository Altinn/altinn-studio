using System;
using System.Collections.Generic;
using System.Linq;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

internal static class LayoutEdits
{
    internal static void CheckComponent(this AppFileEdit edit, LayoutComponentEntry component)
    {
        SerializationCompat.ThrowIfNull(component, nameof(component));
        if (!ReferenceEquals(component.Document, edit.Document))
        {
            throw new ArgumentException("The component is not from the document being changed.", nameof(component));
        }
    }

    internal static void SetShownValidations(this AppFileEdit edit, V8ShownValidations shown, IEnumerable<string> types)
    {
        SerializationCompat.ThrowIfNull(shown, nameof(shown));
        SerializationCompat.ThrowIfNull(types, nameof(types));
        if (!ReferenceEquals(shown.Document, edit.Document))
        {
            throw new ArgumentException("The list is not from the document being changed.", nameof(shown));
        }

        edit.Json.Replace(shown.List, "[" + string.Join(", ", types.Select(NanoJsonEdit.Quote)) + "]");
    }
}
