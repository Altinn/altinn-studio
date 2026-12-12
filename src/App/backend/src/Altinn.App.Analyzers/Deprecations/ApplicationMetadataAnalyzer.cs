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

        // FormDataWrapperAnalyzer owns missing, duplicate and unreadable files (ALTINNAPP0002).
        if (MetadataFile.FindSingle(compilationContext.Options.AdditionalFiles) is not { } file)
            return;

        foreach (var diagnostic in CollectDiagnostics(file, compilationContext.CancellationToken))
        {
            compilationContext.ReportDiagnostic(diagnostic);
        }
    }

    internal static List<Diagnostic> CollectDiagnostics(AdditionalText file, CancellationToken token)
    {
        using var reader = AppFileJson.CreateReader();
        if (
            file.GetText(token) is not { } source
            || MetadataBindings.Parse(source.ToString(), reader, out var root) is not { } bindings
        )
        {
            return [];
        }

        var document = new MetadataDocument(file.Path, source, root, bindings);
        var diagnostics = new List<Diagnostic>();
        MetadataDeprecationUtils.CollectDeprecationDiagnostics(document, diagnostics);
        MetadataFieldUtils.CollectFieldDiagnostics(document, diagnostics);
        ProcessEndDeletionUtils.CollectDiagnostics(document, diagnostics);
        TaskIdDeprecationUtils.CollectDiagnostics(document, diagnostics);
        return diagnostics;
    }
}
