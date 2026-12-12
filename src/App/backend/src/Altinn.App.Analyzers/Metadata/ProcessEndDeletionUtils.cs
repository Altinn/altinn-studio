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
    internal static void CollectDiagnostics(MetadataDocument document, List<Diagnostic> diagnostics)
    {
        var autoDelete = document.Root.GetPropertyIgnoreCase("autoDeleteOnProcessEnd");
        if (!autoDelete.TryGetBool(out var deletes) || !deletes)
        {
            return;
        }

        var preventDays = document.Root.GetPropertyIgnoreCase("preventInstanceDeletionForDays");
        if (!preventDays.TryGetDouble(out var days) || days <= 0)
        {
            return;
        }

        diagnostics.Add(
            Diagnostic.Create(
                Diagnostics.Metadata.AutoDeleteWithDeletionPrevention,
                document.LocationOf(preventDays),
                days
            )
        );
    }
}
