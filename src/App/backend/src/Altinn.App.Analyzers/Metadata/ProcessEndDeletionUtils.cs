using Altinn.App.Analyzers.Utils;
using Altinn.Studio.Common.Serialization;

namespace Altinn.App.Analyzers.Metadata;

/// <summary>
/// Checks that <c>applicationmetadata.json</c> does not both delete the instance when its process ends
/// (<c>autoDeleteOnProcessEnd</c>) and forbid deleting it for a number of days after it is archived
/// (<c>preventInstanceDeletionForDays</c>). Ending the process archives the instance, so the two settings
/// cannot both hold.
/// </summary>
internal static class ProcessEndDeletionUtils
{
    /// <summary>
    /// Appends a diagnostic when the given applicationmetadata.json combines the two settings.
    /// </summary>
    internal static void CollectDiagnostics(AdditionalText text, CancellationToken token, List<Diagnostic> diagnostics)
    {
        string? textContent = text.GetText(token)?.ToString();
        if (textContent is null)
        {
            return;
        }

        using var reader = AppFileJson.CreateReader();
        if (!reader.TryRead(textContent, out var appMetadata, out _) || appMetadata.Type != NanoJsonType.Object)
        {
            // Malformed JSON and structural errors are reported by the FormDataWrapperAnalyzer (ALTINNAPP0002).
            return;
        }

        var autoDelete = appMetadata.GetPropertyIgnoreCase("autoDeleteOnProcessEnd");
        if (!autoDelete.TryGetBool(out var deletes) || !deletes)
        {
            return;
        }

        var preventDays = appMetadata.GetPropertyIgnoreCase("preventInstanceDeletionForDays");
        if (!preventDays.TryGetDouble(out var days) || days <= 0)
        {
            return;
        }

        diagnostics.Add(
            Diagnostic.Create(
                Diagnostics.Metadata.AutoDeleteWithDeletionPrevention,
                FileLocationHelper.GetLocation(text, preventDays.Start, preventDays.End),
                days
            )
        );
    }
}
