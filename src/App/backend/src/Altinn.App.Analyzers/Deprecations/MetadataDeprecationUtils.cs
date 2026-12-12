using Altinn.App.Analyzers.Metadata;
using Altinn.Studio.Common.Serialization;

namespace Altinn.App.Analyzers.Deprecations;

/// <summary>
/// Reports configuration in <c>applicationmetadata.json</c> that is no longer
/// supported by this version of the app backend (see <see cref="Diagnostics.Deprecations"/>).
/// </summary>
internal static class MetadataDeprecationUtils
{
    /// <summary>
    /// Inspects the given applicationmetadata.json file and appends a diagnostic for each
    /// deprecated property found.
    /// </summary>
    internal static void CollectDeprecationDiagnostics(MetadataDocument document, List<Diagnostic> diagnostics)
    {
        CollectEnablePdfCreation(document, diagnostics);
        CollectLegacyEFormidling(document, diagnostics);
    }

    private static void CollectEnablePdfCreation(MetadataDocument document, List<Diagnostic> diagnostics)
    {
        foreach (var dataType in document.Root.GetProperty("dataTypes").EnumerateArray())
        {
            var enablePdfCreation = dataType.GetProperty("enablePdfCreation");
            if (!enablePdfCreation.TryGetBool(out var enabled) || !enabled)
            {
                continue;
            }

            var idText = dataType.GetProperty("id").TryGetString(out var id) ? id : "<unknown>";

            diagnostics.Add(
                Diagnostic.Create(
                    Diagnostics.Deprecations.EnablePdfCreation,
                    document.LocationOf(enablePdfCreation),
                    idText
                )
            );
        }
    }

    private static void CollectLegacyEFormidling(MetadataDocument document, List<Diagnostic> diagnostics)
    {
        var eFormidling = document.Root.GetProperty("eFormidling");
        if (eFormidling.Type is NanoJsonType.Undefined or NanoJsonType.Null)
        {
            return;
        }

        diagnostics.Add(
            Diagnostic.Create(Diagnostics.Deprecations.LegacyEFormidling, document.LocationOf(eFormidling))
        );
    }
}
