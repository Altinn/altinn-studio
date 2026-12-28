using Altinn.App.Analyzers.Process;

namespace Altinn.App.Analyzers;

/// <summary>
/// Checks the signing tasks in <c>config/process/process.bpmn</c> against <c>config/applicationmetadata.json</c> at
/// build time. The app runs with a signing task that requires no signature, or that does not keep its signatures to
/// the app, and with a task that signs its own form data with shadow fields, so nothing else shows it.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SigningTaskAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        [
            Diagnostics.Process.SigningTaskRequiresNoSignature,
            Diagnostics.Process.SigningDataTypeNotRestricted,
            Diagnostics.Process.SignedFormDataHasShadowFields,
        ];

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
        SigningTaskUtils.CollectDiagnostics(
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
