using System.Globalization;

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
            var modelDiagnostics = new List<Diagnostic>();
            try
            {
                modelPathNode = FormDataWrapperUtils.CreateRootSymbolNode(
                    classFullName,
                    compilationContext.Compilation,
                    modelDiagnostics,
                    classLocation
                );
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // FormDataWrapperGenerator fails for this model too, and reports it as ALTINNAPP0004. Catching it here
                // keeps the diagnostics for the other models.
                continue;
            }
            diagnostics.AddRange(modelDiagnostics);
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

        // Models that share a type have the same diagnostic for a property in it
        foreach (var diagnostic in diagnostics.Distinct(DiagnosticComparer.Instance))
        {
            compilationContext.ReportDiagnostic(diagnostic);
        }
    }

    private sealed class DiagnosticComparer : IEqualityComparer<Diagnostic>
    {
        public static readonly DiagnosticComparer Instance = new();

        public bool Equals(Diagnostic? x, Diagnostic? y) =>
            x is not null
            && y is not null
            && x.Id == y.Id
            && x.Location == y.Location
            && x.GetMessage(CultureInfo.InvariantCulture) == y.GetMessage(CultureInfo.InvariantCulture);

        public int GetHashCode(Diagnostic obj) => obj.Location.GetHashCode();
    }
}
