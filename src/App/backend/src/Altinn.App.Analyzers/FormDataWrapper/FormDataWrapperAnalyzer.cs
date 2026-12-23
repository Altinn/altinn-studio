namespace Altinn.App.Analyzers.FormDataWrapper;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public class FormDataWrapperAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        [Diagnostics.FormDataWrapperGenerator.AppMetadataError, Diagnostics.FormDataWrapperGenerator.ModelNotSupported];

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
        if (appMetadataFiles.Count == 0)
        {
            compilationContext.ReportDiagnostic(
                Diagnostic.Create(
                    Diagnostics.FormDataWrapperGenerator.AppMetadataError,
                    Location.None,
                    "No applicationmetadata.json file found"
                )
            );
            return;
        }

        if (appMetadataFiles.Count > 1)
        {
            compilationContext.ReportDiagnostic(
                Diagnostic.Create(
                    Diagnostics.FormDataWrapperGenerator.AppMetadataError,
                    Location.Create(appMetadataFiles[0].Path, default, default),
                    "Multiple applicationmetadata.json file found"
                )
            );
            return;
        }

        var appMetadata = appMetadataFiles[0];
        var diagnostics = new List<Diagnostic>();
        foreach (
            var (classFullName, classLocation) in FormDataWrapperUtils.ParseModelClassOrDiagnostic(
                appMetadata,
                compilationContext.CancellationToken,
                diagnostics
            )
        )
        {
            ModelPathNode? modelPathNode;
            try
            {
                modelPathNode = FormDataWrapperUtils.CreateRootSymbolNode(
                    classFullName,
                    compilationContext.Compilation,
                    diagnostics
                );
            }
            catch (NotSupportedException e)
            {
                // FormDataWrapperGenerator leaves out the wrapper for this model, and only this one
                diagnostics.Add(
                    Diagnostic.Create(
                        Diagnostics.FormDataWrapperGenerator.ModelNotSupported,
                        // On the property, where #pragma can suppress it, or else on the model in applicationmetadata.json
                        (e as ModelNotSupportedException)?.Location
                            ?? classLocation,
                        classFullName,
                        e.Message
                    )
                );
                continue;
            }
            if (modelPathNode is null)
            {
                diagnostics.Add(
                    Diagnostic.Create(
                        Diagnostics.FormDataWrapperGenerator.AppMetadataError,
                        classLocation,
                        $"Could not find class {classFullName} in the compilation"
                    )
                );
            }
        }

        foreach (var diagnostic in diagnostics)
        {
            compilationContext.ReportDiagnostic(diagnostic);
        }
    }
}
