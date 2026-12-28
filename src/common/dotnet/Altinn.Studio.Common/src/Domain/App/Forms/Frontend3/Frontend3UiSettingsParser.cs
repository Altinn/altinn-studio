using System;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>Frontend 3 selects a receipt page by name in the settings of the form.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class Frontend3UiSettingsParser
{
    internal const string Receipt = "receiptLayoutName";

    /// <summary>The optional name of the page shown after submission.</summary>
    public static bool TryParseReceipt(
        FormsUiSettingsDocument document,
        out string? name,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        if (!AppFileJson.TryReadString(document.Root, Receipt, out name, out var wrong, out var at, exactCase: true))
        {
            problem = new AppFileProblem(wrong, "/" + Receipt, document.Range(at));
            return false;
        }
        problem = null;
        return true;
    }
}

/// <summary>Writes settings specific to frontend 3.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class Frontend3UiSettingsWriter
{
    /// <summary>Removes the receipt page selection.</summary>
    public static void RemoveReceiptLayoutName(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        if (edit.Document is not FormsUiSettingsDocument document)
            throw new InvalidOperationException("Expected UI settings.");
        if (AppFileJson.Find(document.Root, Frontend3UiSettingsParser.Receipt, out var property, exactCase: true) == 1)
            edit.Json.Remove(document.Root, property);
    }
}
