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

        var modelPathNodesProvider = rootClasses.Combine(context.CompilationProvider).Select(CreateNodeTree);

        context.RegisterSourceOutput(modelPathNodesProvider, GenerateFromNode);
    }

    private static IEnumerable<string> ExtractRootClassesFromAppMetadata(
        AdditionalText additionalText,
        CancellationToken cancellationToken
    )
    {
        var result = FormDataWrapperUtils.ParseModelClassOrDiagnostic(additionalText, cancellationToken);
        return result.Select(t => t.classFullName);
    }

    private static ModelPathNode? CreateNodeTree((string, Compilation) tuple, CancellationToken cancellationToken)
    {
        var (classFullName, compilation) = tuple;

        try
        {
            return FormDataWrapperUtils.CreateRootSymbolNode(classFullName, compilation, []);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Roslyn drops all of a generator's output when it throws (CS8785), so a model the generator cannot
            // read would take the wrappers of the other models with it. Reading the model gives a property it cannot
            // handle a node that throws NotSupportedException, so this is a safety net, and the app reads and writes
            // such a model through ReflectionFormDataWrapper.
            return null;
        }
    }

    private static void GenerateFromNode(SourceProductionContext context, ModelPathNode? node)
    {
        if (node is null)
        {
            return;
        }
        var sourceText = SourceTextGenerator.SourceTextGenerator.GenerateSourceText(node);
        context.AddSource(node.Name.Split('_').Last() + "FormDataWrapper.g.cs", sourceText);
    }
}
