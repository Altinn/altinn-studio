using Microsoft.CodeAnalysis.Text;

namespace Altinn.App.Analyzers.Deprecations;

/// <summary>
/// Reports the v8 <c>taskId</c> of data types in <c>applicationmetadata.json</c>, which binds nothing in v9.
/// </summary>
internal static class TaskIdDeprecationUtils
{
    /// <summary>
    /// Appends a diagnostic on every non-empty <c>taskId</c> in the given applicationmetadata.json.
    /// </summary>
    internal static void CollectDiagnostics(AdditionalText text, CancellationToken token, List<Diagnostic> diagnostics)
    {
        // Unreadable files are reported by the FormDataWrapperAnalyzer (ALTINNAPP0002).
        if (text.GetText(token) is not { } source || MetadataBindings.Parse(source.ToString()) is not { } metadata)
        {
            return;
        }

        foreach (var dataType in metadata.DataTypes)
        {
            if (dataType.CheckV9() is not { } finding)
            {
                continue;
            }

            var span = TextSpan.FromBounds(finding.Start, finding.End);
            diagnostics.Add(
                Diagnostic.Create(
                    finding.HasTaskIds ? Diagnostics.Deprecations.TaskIdNextToTaskIds : Diagnostics.Deprecations.TaskId,
                    Location.Create(text.Path, span, source.Lines.GetLinePositionSpan(span)),
                    finding.DataTypeId,
                    finding.TaskId
                )
            );
        }
    }
}
