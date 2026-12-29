using Altinn.App.Analyzers.Metadata;
using Altinn.App.Analyzers.Utils;

namespace Altinn.App.Analyzers.Deprecations;

/// <summary>
/// Reports the misspelled <c>allowedContributers</c> of data types in <c>applicationmetadata.json</c>, which the app
/// backend no longer supports: it refuses to start with a non-empty one rather than lose the writer restriction.
/// </summary>
internal static class MisspelledContributorsUtils
{
    /// <summary>
    /// Appends a diagnostic on every <c>allowedContributers</c> in the given applicationmetadata.json, whatever its
    /// value.
    /// </summary>
    internal static void CollectDiagnostics(AdditionalText text, CancellationToken token, List<Diagnostic> diagnostics)
    {
        // Unreadable files are reported by the FormDataWrapperAnalyzer (ALTINNAPP0002).
        if (MetadataFile.TryRead(text, token) is not { } metadata)
        {
            return;
        }

        foreach (var dataType in metadata.DataTypes.All)
        {
            if (dataType.MisspelledAllowedContributors is not { } misspelled)
            {
                continue;
            }

            diagnostics.Add(
                Diagnostic.Create(
                    Diagnostics.Deprecations.AllowedContributers,
                    FileLocationHelper.GetLocation(text, misspelled.Start, misspelled.End),
                    dataType.Id
                )
            );
        }
    }
}
