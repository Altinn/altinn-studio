using Altinn.App.Analyzers.Metadata;

namespace Altinn.App.Analyzers.Deprecations;

/// <summary>
/// Reports the v8 <c>taskId</c> of data types in <c>applicationmetadata.json</c>, which binds nothing in v9.
/// </summary>
internal static class TaskIdDeprecationUtils
{
    /// <summary>
    /// Appends a diagnostic on every non-empty <c>taskId</c> in the given applicationmetadata.json.
    /// </summary>
    internal static void CollectDiagnostics(MetadataDocument document, List<Diagnostic> diagnostics)
    {
        foreach (var dataType in document.Bindings.DataTypes)
        {
            if (dataType.CheckV9() is not { } finding)
            {
                continue;
            }

            diagnostics.Add(
                Diagnostic.Create(
                    finding.HasTaskIds ? Diagnostics.Deprecations.TaskIdNextToTaskIds : Diagnostics.Deprecations.TaskId,
                    document.LocationOf(finding.Start, finding.End),
                    finding.DataTypeId,
                    finding.TaskId
                )
            );
        }
    }
}
