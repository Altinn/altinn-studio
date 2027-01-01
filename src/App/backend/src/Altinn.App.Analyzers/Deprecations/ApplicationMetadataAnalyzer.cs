using Altinn.App.Analyzers.Metadata;

namespace Altinn.App.Analyzers.Deprecations;

/// <summary>
/// Validates <c>applicationmetadata.json</c> at build time: it reports use of configuration that is no
/// longer honored by this version of the app backend, and configuration the app backend cannot act on as
/// written, so apps fail the build instead of silently shipping a broken feature. This is the umbrella
/// entry point for applicationmetadata.json checks — additional rule groups can be added here as more
/// collectors.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ApplicationMetadataAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        [
            Diagnostics.Deprecations.EnablePdfCreation,
            Diagnostics.Deprecations.LegacyEFormidling,
            Diagnostics.Deprecations.TaskId,
            Diagnostics.Deprecations.TaskIdNextToTaskIds,
            Diagnostics.Deprecations.AllowedContributers,
            Diagnostics.Metadata.DuplicateFieldId,
            Diagnostics.Metadata.UnknownFieldDataType,
            Diagnostics.Metadata.AutoDeleteWithDeletionPrevention,
        ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationAction(CompilationAnalysisAction);
    }

    private void CompilationAnalysisAction(CompilationAnalysisContext compilationContext)
    {
        if (!compilationContext.Options.AnalyzerConfigOptionsProvider.IsAltinnApp())
            return;

        var appMetadataFiles = compilationContext
            .Options.AdditionalFiles.Where(FormDataWrapperUtils.IsApplicationMetadataFile)
            .ToList();

        // The FormDataWrapperAnalyzer owns reporting of missing/duplicate applicationmetadata.json,
        // so we only act when there's exactly one file to inspect.
        if (appMetadataFiles.Count != 1)
            return;

        var diagnostics = new List<Diagnostic>();
        MetadataDeprecationUtils.CollectDeprecationDiagnostics(
            appMetadataFiles[0],
            compilationContext.CancellationToken,
            diagnostics
        );
        MetadataFieldUtils.CollectFieldDiagnostics(
            appMetadataFiles[0],
            compilationContext.CancellationToken,
            diagnostics
        );
        ProcessEndDeletionUtils.CollectDiagnostics(
            appMetadataFiles[0],
            compilationContext.CancellationToken,
            diagnostics
        );
        TaskIdDeprecationUtils.CollectDiagnostics(
            appMetadataFiles[0],
            compilationContext.CancellationToken,
            diagnostics
        );
        MisspelledContributorsUtils.CollectDiagnostics(
            appMetadataFiles[0],
            compilationContext.CancellationToken,
            diagnostics
        );

        foreach (var diagnostic in diagnostics)
        {
            compilationContext.ReportDiagnostic(diagnostic);
        }
    }
}
