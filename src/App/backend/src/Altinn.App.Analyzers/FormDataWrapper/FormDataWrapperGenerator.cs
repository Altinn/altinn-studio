namespace Altinn.App.Analyzers;

/// <summary>
/// Generate IFormDataWrapper implementations for classes in models/*.cs in the app.
/// </summary>
[Generator]
public class FormDataWrapperGenerator : IIncrementalGenerator
{
    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var isAltinnApp = context.AnalyzerConfigOptionsProvider.Select(static (provider, _) => provider.IsAltinnApp());

        var rootClasses = context
            .AdditionalTextsProvider.Where(FormDataWrapperUtils.IsApplicationMetadataFile)
            .Combine(isAltinnApp)
            .Where(static tuple => tuple.Right)
            .Select(static (tuple, _) => tuple.Left)
            .SelectMany(ExtractRootClassesFromAppMetadata);

        var wrappers = rootClasses.Combine(context.CompilationProvider).Select(GenerateWrapper);

        context.RegisterSourceOutput(wrappers, AddWrapper);
    }

    private static IEnumerable<(string classFullName, Location classLocation)> ExtractRootClassesFromAppMetadata(
        AdditionalText additionalText,
        CancellationToken cancellationToken
    )
    {
        return FormDataWrapperUtils.ParseModelClassOrDiagnostic(additionalText, cancellationToken);
    }

    private static GeneratedWrapper GenerateWrapper(
        ((string classFullName, Location classLocation) model, Compilation compilation) tuple,
        CancellationToken cancellationToken
    )
    {
        var ((classFullName, classLocation), compilation) = tuple;
        return GeneratedWrapper.Create(
            classFullName,
            classLocation,
            () => FormDataWrapperUtils.CreateRootSymbolNode(classFullName, compilation, []),
            SourceTextGenerator.SourceTextGenerator.GenerateSourceText
        );
    }

    private static void AddWrapper(SourceProductionContext context, GeneratedWrapper wrapper)
    {
        if (wrapper.Diagnostic is not null)
        {
            context.ReportDiagnostic(wrapper.Diagnostic);
        }
        if (wrapper.HintName is not null && wrapper.SourceText is not null)
        {
            context.AddSource(wrapper.HintName, wrapper.SourceText);
        }
    }
}

/// <summary>
/// The generated wrapper for one data model, or the ALTINNAPP0004 diagnostic when the generator failed for it
/// </summary>
public sealed record GeneratedWrapper(string? HintName, string? SourceText, Diagnostic? Diagnostic)
{
    /// <summary>
    /// Reads the model and generates its wrapper. Roslyn drops all of a generator's output when it throws (CS8785), so
    /// an exception for one model would take the wrappers of the other models with it. It is reported instead, and the
    /// app reads and writes that model through ReflectionFormDataWrapper.
    /// </summary>
    public static GeneratedWrapper Create(
        string classFullName,
        Location classLocation,
        Func<ModelPathNode?> readModel,
        Func<ModelPathNode, string> generateSourceText
    )
    {
        try
        {
            // A class that is not in the compilation is reported by FormDataWrapperAnalyzer
            if (readModel() is not { } node)
            {
                return new GeneratedWrapper(null, null, null);
            }
            return new GeneratedWrapper(
                node.Name.Split('_').Last() + "FormDataWrapper.g.cs",
                generateSourceText(node),
                null
            );
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new GeneratedWrapper(
                null,
                null,
                Diagnostic.Create(
                    Diagnostics.FormDataWrapperGenerator.GeneratorFailed,
                    classLocation,
                    classFullName,
                    $"{e.GetType().Name}: {e.Message}"
                )
            );
        }
    }
}
