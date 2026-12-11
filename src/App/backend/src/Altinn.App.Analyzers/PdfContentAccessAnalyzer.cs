using Altinn.App.Analyzers.Authorization;

namespace Altinn.App.Analyzers;

/// <summary>
/// Checks the app's PDFs at build time for content whose access the PDF does not keep. The app creates PDFs as the
/// service owner, and everyone who can read the instance's PDFs sees what the service owner could read when the PDF
/// was created.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class PdfContentAccessAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        [Diagnostics.Authorization.PdfShowsRestrictedData, Diagnostics.Authorization.PdfUsesAuthContext];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationAction(CompilationAnalysisAction);
    }

    private static void CompilationAnalysisAction(CompilationAnalysisContext compilationContext)
    {
        if (!compilationContext.Options.AnalyzerConfigOptionsProvider.IsAltinnApp())
            return;

        var diagnostics = new List<Diagnostic>();
        PdfContentAccessUtils.CollectDiagnostics(
            compilationContext.Options.AdditionalFiles,
            compilationContext.CancellationToken,
            diagnostics
        );

        foreach (var diagnostic in diagnostics)
        {
            compilationContext.ReportDiagnostic(diagnostic);
        }
    }
}
