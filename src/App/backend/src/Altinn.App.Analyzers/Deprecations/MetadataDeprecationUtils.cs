using Altinn.App.Analyzers.Utils;
using Altinn.Studio.Common.Serialization;

namespace Altinn.App.Analyzers.Deprecations;

/// <summary>
/// Parses <c>applicationmetadata.json</c> and reports use of configuration that is no longer
/// supported by this version of the app backend (see <see cref="Diagnostics.Deprecations"/>).
/// </summary>
internal static class MetadataDeprecationUtils
{
    /// <summary>
    /// Inspects the given applicationmetadata.json file and appends a diagnostic for each
    /// deprecated property found.
    /// </summary>
    internal static void CollectDeprecationDiagnostics(
        AdditionalText text,
        CancellationToken token,
        List<Diagnostic> diagnostics
    )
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

        CollectEnablePdfCreation(text, appMetadata, diagnostics);
        CollectLegacyEFormidling(text, appMetadata, diagnostics);
    }

    private static void CollectEnablePdfCreation(
        AdditionalText text,
        NanoJsonValue appMetadata,
        List<Diagnostic> diagnostics
    )
    {
        foreach (var dataType in appMetadata.GetProperty("dataTypes").EnumerateArray())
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
                    FileLocationHelper.GetLocation(text, enablePdfCreation.Start, enablePdfCreation.End),
                    idText
                )
            );
        }
    }

    private static void CollectLegacyEFormidling(
        AdditionalText text,
        NanoJsonValue appMetadata,
        List<Diagnostic> diagnostics
    )
    {
        var eFormidling = appMetadata.GetProperty("eFormidling");
        if (eFormidling.Type is NanoJsonType.Undefined or NanoJsonType.Null)
        {
            return;
        }

        diagnostics.Add(
            Diagnostic.Create(
                Diagnostics.Deprecations.LegacyEFormidling,
                FileLocationHelper.GetLocation(text, eFormidling.Start, eFormidling.End)
            )
        );
    }
}
